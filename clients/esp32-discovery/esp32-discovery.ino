/*
 * AiLocalVoiceServer - ESP32 mDNS/DNS-SD discovery client
 * -------------------------------------------------------
 * Discovers a running AiLocalVoiceServer (desktop .NET or Android app) on the
 * same Wi-Fi network without any hard-coded IP, using ONLY the mDNS support
 * already built into the ESP32 Arduino core (<ESPmDNS.h>): no extra library.
 *
 * For each discovered server it prints the device name (instance name), the
 * IPv4 address and the HTTP port, then calls the /health endpoint of the first
 * one as a proof of reachability.
 *
 * Service announced by the servers:
 *   type : _ailocalvoice._tcp
 *   TXT  : name=.., port=.., ip=.., version=.., platform=windows|android, api=http://ip:port
 *
 * The type label is at most 15 bytes (RFC 6763): "ailocalvoice" is 13, the longer
 * "ailocalvoiceserver" is 18 and every publisher refuses it.
 *
 * Tested with Arduino-ESP32 core 2.x. On core 3.x the mDNS API was reworked
 * (MDNS.queryService / address / port still exist, but verify signatures).
 */

#include <WiFi.h>
#include <ESPmDNS.h>
#include <HTTPClient.h>

// --- configure your network -------------------------------------------------
static const char * WIFI_SSID = "YOUR_SSID";
static const char * WIFI_PASS = "YOUR_PASSWORD";
// ---------------------------------------------------------------------------

// DNS-SD service parameters: name and proto WITHOUT the leading underscore
// (_ailocalvoice._tcp  ->  "ailocalvoice", "tcp")
static const char * SERVICE = "ailocalvoice";
static const char * PROTO   = "tcp";

struct Server {
  String    name;   // device name in operation (instance name)
  String    host;   // mDNS target host, e.g. "sparky.local"
  IPAddress ip;
  uint16_t  port = 0;
};

static Server g_server;

/** Browses the service and fills g_server with the first reachable server. */
bool discoverServer() {
  int count = MDNS.queryService(SERVICE, PROTO);
  Serial.printf("mDNS: %d server(s) found for _%s._%s\n", count, SERVICE, PROTO);
  if (count <= 0) return false;

  for (int i = 0; i < count; i++) {
    IPAddress ip = MDNS.address(i);
    uint16_t  port = MDNS.port(i);
    if ((uint32_t) ip == 0 || port == 0) continue;   // unresolved entry

    g_server.name = MDNS.serviceName(i);             // device name in operation
    g_server.host = MDNS.hostname(i);                // e.g. "sparky.local"
    g_server.ip   = ip;
    g_server.port = port;

    Serial.printf("  [%d] name='%s' host=%s ip=%s port=%u\n",
                  i, g_server.name.c_str(), g_server.host.c_str(),
                  g_server.ip.toString().c_str(), g_server.port);
    return true;
  }
  return false;
}

void setup() {
  Serial.begin(115200);
  delay(300);
  Serial.println("\nAiLocalVoiceServer ESP32 discovery");

  WiFi.mode(WIFI_STA);
  WiFi.begin(WIFI_SSID, WIFI_PASS);
  Serial.print("Wi-Fi");
  while (WiFi.status() != WL_CONNECTED) {
    delay(500);
    Serial.print(".");
  }
  Serial.printf("\nconnected, ESP32 ip=%s\n", WiFi.localIP().toString().c_str());

  // Start the mDNS stack (needed to issue queries).
  if (!MDNS.begin("esp32-client")) {
    Serial.println("MDNS.begin failed");
    return;
  }
  delay(500);   // let the mDNS stack come up

  if (!discoverServer()) {
    Serial.println("No AiLocalVoiceServer found on this network");
    return;
  }

  // Proof of reachability: GET the health endpoint of the discovered server.
  HTTPClient http;
  String url = "http://" + g_server.ip.toString() + ":" + String(g_server.port) + "/health";
  Serial.printf("GET %s\n", url.c_str());
  http.begin(url);
  http.setTimeout(5000);
  int code = http.GET();
  Serial.printf("  -> HTTP %d\n", code);
  if (code == 200) {
    Serial.println(http.getString());
  }
  http.end();

  // From here: point your HTTP calls at
  //   http://<g_server.ip>:<g_server.port>/v1/chat/completions   (OpenAI-compatible)
  //   http://<g_server.ip>:<g_server.port>/v1/audio/transcriptions
  //   http://<g_server.ip>:<g_server.port>/v1/audio/speech
}

void loop() {
  // Re-discover every 60 s (servers may restart or change IP).
  static uint32_t last = 0;
  if (millis() - last > 60000) {
    last = millis();
    if (discoverServer()) {
      Serial.printf("server: %s @ %s:%u\n", g_server.name.c_str(),
                    g_server.ip.toString().c_str(), g_server.port);
    }
  }
  delay(1000);
}
