# ESP32 discovery client

Minimal Arduino sketch that finds a running **AiLocalVoiceServer** on the local
network without any hard-coded IP, using the mDNS/DNS-SD support that is already
part of the ESP32 Arduino core (`<ESPmDNS.h>`): **no extra library, a few KB**.

## What the servers announce

Both the desktop `.NET` server and the Android app register the same DNS-SD
service while their HTTP API is running:

| Field | Value |
|---|---|
| Service type | `_ailocalvoiceserver._tcp` |
| Instance name | **device name in operation** (Windows machine name / Android model, or `Server:Announce:Name`) |
| Port | the **HTTP port in use** (e.g. `17500`) |
| Host / IP | the **LAN IPv4 in use** (A record of `<instance>.local`) |
| TXT | `name=`, `port=`, `ip=`, `version=`, `platform=windows|android`, `api=http://ip:port`, `endpoints=chat,stt,tts` |

So a client gets exactly the three things it needs — **IP, port and device
name** — from one browse.

## How the sketch works

```cpp
int n = MDNS.queryService("ailocalvoiceserver", "tcp");  // leading '_' omitted
for (int i = 0; i < n; i++) {
  String    name = MDNS.serviceName(i);   // device name
  IPAddress ip   = MDNS.address(i);       // LAN IP
  uint16_t  port = MDNS.port(i);          // HTTP port
}
```

Then it calls `http://<ip>:<port>/health` to prove reachability and can be
pointed at the OpenAI-compatible endpoints (`/v1/chat/completions`,
`/v1/audio/transcriptions`, `/v1/audio/speech`).

Set `WIFI_SSID` / `WIFI_PASS` at the top of the sketch and flash it. Open the
serial monitor at 115200 baud.

## Caveats

- mDNS is **multicast** (224.0.0.251:5353): ESP32 and server must be on the
  **same** Wi-Fi/LAN and the router must not block multicast (AP/client
  isolation). On networks that block it, use a fixed IP instead.
- Android: the app holds a `MulticastLock` while the server runs, so it answers
  mDNS queries on Wi-Fi.
- Arduino-ESP32 core 2.x is assumed; core 3.x reworked the mDNS API (the
  `queryService/address/port` calls are still present — verify signatures).

## Verify from a PC (optional)

Any mDNS browser sees the same service:

```bash
# Linux (avahi)
avahi-browse -rt _ailocalvoiceserver._tcp
# macOS
dns-sd -B _ailocalvoiceserver._tcp
# Windows 10/11 (with Bonjour/dns-sd installed)
dns-sd -B _ailocalvoiceserver._tcp
```
