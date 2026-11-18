# Regole di normalizzazione TTS: italiano

Si applicano insieme a regole-tts-generiche.md. In caso di conflitto prevale questo file.
Legenda: [T] = ipotesi da verificare a orecchio (A/B). Le altre regole derivano dalla grammatica italiana o da bug osservati nel normalizzatore.

---

## 0. Impostazioni

IT-001 Modello Supertonic 3, `lang="it"` sempre esplicito.
IT-002 Locale numerico: punto = migliaia, virgola = decimale. Valori con punto e 1–2 cifre dopo ("3.5") si trattano come decimali all'inglese.
IT-003 Usa un generatore di numeri italiano (es. num2words lang="it") e poi applica IT-101 (accento di -tré).

## 1. Numeri

### 1.1 Cardinali
IT-101 Ogni numero composto che termina in "tre" richiede l'accento finale: ventitré, trentatré, centotré, trecentotrentatré, milletré, duemilaventitré. La parola "tre" da sola resta senza accento. (num2words lo perde nei composti lunghi, es. 333 e 2023.)
IT-102 "mille" invariato (mille euro). Oltre: duemila, tremila... ("mila" per i multipli).
IT-103 Dopo "milione", "miliardo", "bilione" serve "di" prima del sostantivo: "due milioni di persone", "un miliardo di euro". Non serve dopo "mille/mila" né dopo centinaia.
IT-104 Un milione → "un milione", due milioni → "due milioni".

### 1.2 Uno, un, una, un'
IT-110 "1" da solo → "uno".
IT-111 "1" davanti a sostantivo maschile → "un" (un anno, un euro, un libro).
IT-112 "1" davanti a maschile che inizia con s+consonante, z, gn, ps, x, y → "uno" (uno studente, uno zaino).
IT-113 "1" davanti a sostantivo femminile → "una" (una persona); davanti a vocale → "un'" (un'ora, un'amica).
IT-114 Genere del sostantivo: euristica sulla parola successiva (es. -a, -à, -ione, -tà → femminile) più lista di eccezioni (es. problema, giorno, mano, uomo). Se incerto, usa la forma maschile.
IT-115 Composti: "21 anni" → "ventuno anni" (o "ventun anni"); "21 donne" → "ventuno donne". Scegli una forma e usala sempre.
IT-116 "1 %" → "uno per cento". "1 €" → "un euro".

### 1.3 Decimali e percentuali
IT-120 Decimale con 1–2 cifre: "3,14" → "tre virgola quattordici".
IT-121 Decimale con 3+ cifre: cifra per cifra ("3,141" → "tre virgola uno quattro uno").
IT-122 Zero iniziale: cifra per cifra ("3,05" → "tre virgola zero cinque"; "0,5" → "zero virgola cinque").
IT-123 Percentuale: "15%" → "quindici per cento"; "15,5%" → "quindici virgola cinque per cento"; "10-20%" → "dal dieci al venti per cento"; "%" con o senza spazio.
IT-124 "‰" → "per mille".
IT-125 Intero con migliaia: "1.234.567" → "un milione duecentotrentaquattromilacinquecentosessantasette" (IT-101 se serve).

### 1.4 Segni, intervalli, operatori
IT-130 "-5" a inizio frase o dopo spazio → "meno cinque"; "+5" → "più cinque".
IT-131 "10-20 anni" → "da dieci a venti anni"; "1990-2000" → "dal millenovecentonovanta al duemila"; "pp. 10-12" → "pagine da dieci a dodici".
IT-132 Risultati sportivi: "2-1" in contesto sportivo → "due a uno"; "1 a 0" → "uno a zero".
IT-133 Operatori: × → "per", ÷ → "diviso", = → "uguale", < → "minore di", > → "maggiore di", ≤ → "minore o uguale a", ≥ → "maggiore o uguale a", ± → "più o meno", ² → "al quadrato", ³ → "al cubo", √ → "radice quadrata di", π → "pi greco", ∞ → "infinito".
IT-134 Spazio-trattino-spazio tra numeri in contesto matematico → "meno".

### 1.5 Ordinali
IT-140 "1°" e "1º" → maschile (primo, secondo, terzo, ... decimo, undicesimo, dodicesimo, ventesimo, ventunesimo, ventitreesimo). "1ª" → femminile (prima, seconda, ...).
IT-141 Dopo il decimo: suffisso -esimo; elisione della vocale finale del cardinale (undici → undicesimo, venti → ventesimo); -tré → -treesimo senza accento (23° → ventitreesimo); -sei → -seiesimo (26° → ventiseiesimo).
IT-142 Il simbolo ° va riconosciuto anche seguito da spazio o fine frase: non usare `\b` dopo °.
IT-143 La lettera "a" dopo cifra NON è un ordinale se separata da spazio ("da 3 a 5", "dal 2 a 5"). Ammetti "1a", "2a" solo senza spazio.
IT-144 "°" dopo cifra e seguito da C, F o K → "gradi Celsius/Fahrenheit/Kelvin" ("20°C" → "venti gradi Celsius"; "1°C" → "un grado Celsius").
IT-145 "°" dopo cifra, in presenza di "gradi", "sotto zero", "sopra zero", o con numero decimale → "gradi" ("45°" → "quarantacinque gradi").
IT-146 "°" dopo cifra davanti a mese, "secolo", "piano", "posto", "classe", "capitolo", "livello", "anno" → ordinale ("il 1° maggio" → "il primo maggio").
IT-147 Se non decidi per contesto, default: ordinale per numeri 1–31 seguiti da mese, gradi negli altri casi.

### 1.6 Frazioni
IT-150 1/2 → "un mezzo"; 1/3 → "un terzo"; 2/3 → "due terzi"; 1/4 → "un quarto"; 3/4 → "tre quarti"; poi denominatore in ordinale plurale (due quinti, tre decimi).
IT-151 Una barra con tre componenti (18/11/2026) è una data, non una frazione.
IT-152 "24/7" → "ventiquattro ore su ventiquattro, sette giorni su sette".

### 1.7 Anni e secoli
IT-160 Anni a 4 cifre → "duemilaventisei", "millenovecentonovantanove" (IT-101 per -tré).
IT-161 Anni a 2 cifre con apostrofo: "'68" → "sessantotto". "anni '90" → "anni novanta".
IT-162 Secoli in numeri romani con contesto: "XX secolo" → "ventesimo secolo"; "XXI secolo" → "ventunesimo secolo".
IT-163 Papi e sovrani: "Giovanni XXIII" → "Giovanni ventitreesimo"; "Luigi XIV" → "Luigi quattordicesimo"; "Elisabetta II" → "Elisabetta seconda"; il genere segue il nome.
IT-164 "a.C." → "avanti Cristo"; "d.C." → "dopo Cristo".

### 1.7 bis Altri numeri
IT-170 Telefoni: prefisso come numero ("+39" → "più trentanove"), il resto cifra per cifra con una virgola ogni 3 cifre.
IT-171 CAP: cifra per cifra. Codice fiscale, targhe, IBAN, PIN, OTP: carattere per carattere.
IT-172 IP: "192.168.1.1" → "uno nove due punto uno sei otto punto uno punto uno" (o per numeri, ma con regola fissa).
IT-173 Versioni: "v2.0.1" → "versione due punto zero punto uno".
IT-174 Strade e codici con lettere: "SS 36" → "strada statale trentasei"; "A1" → "a uno"; "SP 7" → "strada provinciale sette".

## 2. Date e orari

IT-201 Date numeriche gg/mm/aaaa, gg-mm-aaaa, gg.mm.aaaa e aaaa-mm-gg → "diciotto novembre duemilaventisei". L'articolo e la preposizione restano quelli scritti nel testo.
IT-202 Il giorno 1 si legge "primo": "1/5/2026" → "primo maggio duemilaventisei"; "1 maggio" → "primo maggio". Gli altri giorni sono cardinali ("2 maggio" → "due maggio").
IT-203 Anno a 2 cifre: 00–49 → 20xx, 50–99 → 19xx (scelta fissa).
IT-204 Mesi abbreviati: gen., feb., mar., apr., mag., giu., lug., ago., set./sett., ott., nov., dic. → mese esteso. Giorni: lun., mar., mer., gio., ven., sab., dom. ("mar." dopo un numero = marzo; da solo = martedì).
IT-205 Orari "14:30" e "14.30" → "quattordici e trenta"; "9:05" → "nove e cinque"; "15:45" → "quindici e quarantacinque"; "12:00" → "dodici"; "0:00" → "mezzanotte".
IT-206 L'una: "alle 1:00" → "all'una"; "la 1:30" e "le 1:30" → "l'una e trenta"; "dalle 1:00" → "dall'una". Elisione dell'articolo davanti a "una".
IT-207 "ore 14:30" → "ore quattordici e trenta". "14h30" → "quattordici e trenta".
IT-208 "9,30" preceduto da "alle", "ore", "dalle", "le" → orario ("alle nove e trenta"), altrimenti decimale.
IT-209 Durate: "2h 30m" → "due ore e trenta minuti"; "1h" → "un'ora"; "45min" → "quarantacinque minuti"; "10s" → "dieci secondi".
IT-210 Data e ora ISO "2026-11-18T23:31" → data + "alle" + ora.

## 3. Valute

IT-301 "€ 12,50", "12,50 €", "12,50€", "EUR 12,50" → "dodici euro e cinquanta".
IT-302 Decimale a una cifra va riempito a due: "12,5" → "dodici euro e cinquanta".
IT-303 Centesimi sotto 10: "12,05 €" → "dodici euro e cinque centesimi".
IT-304 "1 €" e "1,00 €" → "un euro". "0,50 €" → "cinquanta centesimi". "euro" invariabile.
IT-305 Grandi importi: "2.000.000 €" → "due milioni di euro"; "1.000 €" → "mille euro"; "3 mld €" → "tre miliardi di euro"; "5 M€" → "cinque milioni di euro"; "10k€" → "diecimila euro".
IT-306 Altre valute: "$5" → "cinque dollari" ("$1" → "un dollaro"), "£" → "sterline" (una sterlina), "¥" → "yen" (invariabile), "CHF" → "franchi svizzeri", "USD" → "dollari statunitensi", "BTC" → "bitcoin".
IT-307 "€/kg" → "euro al chilo", "€/mese" → "euro al mese", "€/h" → "euro all'ora".

## 4. Unità di misura (numero + unità; singolare solo se il numero è 1)

IT-401 Lunghezza: km chilometro/i, m metro/i, cm centimetro/i, mm millimetro/i, mi miglio/miglia, ft piede/piedi, in pollice/pollici.
IT-402 Massa: kg chilogrammo/chilogrammi, g grammo/grammi, mg milligrammo/milligrammi, t tonnellata/tonnellate, lb libbra/libbre, oz oncia/once.
IT-403 Volume: l litro/litri, ml millilitro/millilitri, cl centilitro/centilitri, m³ metro cubo/metri cubi, mc idem.
IT-404 Superficie: m² metro quadrato/metri quadrati, mq idem, ha ettaro/ettari, km² chilometro quadrato/chilometri quadrati.
IT-405 Temperatura: °C grado Celsius/gradi Celsius, °F, K kelvin (invariabile).
IT-406 Velocità: km/h chilometro orario/chilometri orari, m/s metro al secondo/metri al secondo, rpm giri al minuto, bpm battiti al minuto.
IT-407 Elettricità ed energia: W watt, kW chilowatt, kWh chilowattora, V volt, A ampere, mAh milliampere ora, Hz hertz, kHz, MHz, GHz (invariabili tranne chilo-/mega-/giga- che restano nel nome), J joule, kcal chilocalorie, cal caloria/calorie.
IT-408 Informatica: B byte, KB chilobyte, MB megabyte, GB gigabyte, TB terabyte, Mbps megabit al secondo, px pixel, dB decibel.
IT-409 Tempo: s secondo/secondi, ms millisecondo/millisecondi, min minuto/minuti, h ora/ore, gg giorno/giorni.
IT-410 Pressione e forza: bar, Pa pascal, N newton.
IT-411 Rapporti: "l/100 km" → "litri ogni cento chilometri"; "ppm" → "parti per milione".
IT-412 Decimali: "1,5 kg" → "uno virgola cinque chilogrammi" (plurale); "0,5 l" → "zero virgola cinque litri".
IT-413 Le unità senza numero si espandono solo se il contesto è chiaro (G-606).

## 5. Abbreviazioni

Applica prima le forme più lunghe. Le forme che richiedono cifre (n., pag., art., cap.) vanno eseguite prima della conversione dei numeri (G-007).

### 5.1 Titoli e persone
IT-501 sig. → "signor" (davanti a nome); sig.ra → "signora"; sig.na → "signorina"; sigg. → "signori".
IT-502 dott. → "dottor"; dott.ssa → "dottoressa"; dr. → "dottor"; dr.ssa → "dottoressa".
IT-503 prof. → "professor"; prof.ssa → "professoressa".
IT-504 ing. → "ingegner"; arch. → "architetto"; avv. → "avvocato"; geom. → "geometra"; rag. → "ragionier"; on. → "onorevole"; sen. → "senatore"; pres. → "presidente"; gen. → "generale"; col. → "colonnello".
IT-505 S.E. → "Sua Eccellenza"; S.S. → "Sua Santità"; mons. → "monsignor".
IT-506 Formule epistolari: Egr. → "egregio"; Gent.mo/Gent.ma → "gentilissimo/gentilissima"; Spett.le → "spettabile"; Ill.mo → "illustrissimo"; Chiar.mo → "chiarissimo"; Preg.mo → "pregiatissimo".
IT-507 Concordanza di genere: se prima c'è un articolo o preposizione femminile (la, una, alla, della, dalla, nella, sulla), usa la forma femminile ("la prof. Bianchi" → "la professoressa Bianchi"; "la dott. Verdi" → "la dottoressa Verdi").

### 5.2 Riferimenti nel testo
IT-510 pag. → "pagina"; pagg. e pp. → "pagine"; p. + numero → "pagina".
IT-511 cap. + numero → "capitolo"; capp. → "capitoli". cap. + nome → "capitano".
IT-512 par. e § → "paragrafo"; art. → "articolo"; artt. → "articoli"; lett. → "lettera"; n. → "numero"; nn. → "numeri"; fig. → "figura"; figg. → "figure"; tab. → "tabella"; tav. → "tavola".
IT-513 vol. → "volume"; voll. → "volumi"; ed. → "edizione"; sez. → "sezione"; doc. → "documento"; all. → "allegato"; rif. → "riferimento"; prot. → "protocollo"; sec. → "secolo" (davanti a numero romano o cifra).
IT-514 cfr. → "confronta"; v. e vd. → "vedi"; ibid. → "ibidem"; op. cit. → "opera citata"; ss. e sgg. → "seguenti"; s.v. → "sotto la voce".
IT-515 es. e p.es. → "per esempio" ("ad esempio" se già presente); ecc. e etc. → "eccetera"; N.B. → "nota bene"; P.S. → "post scriptum"; vs. → "contro"; ca. → "circa".

### 5.3 Contatti e indirizzi
IT-520 tel. → "telefono"; cell. → "cellulare"; int. → "interno"; cod. → "codice"; c/o → "presso".
IT-521 v. + nome → "via"; p.zza e P.za → "piazza"; c.so e C.so → "corso"; v.le e V.le → "viale"; l.go e L.go → "largo"; p.le → "piazzale"; loc. → "località"; fraz. → "frazione"; s.n.c. in indirizzo → "senza numero civico".
IT-522 C.F. → "codice fiscale"; P.IVA e p.iva → "partita Iva"; C.A.P. e CAP → "cap" (parola).
IT-523 Forme societarie: S.p.A. → "esse pi a"; S.r.l. → "esse erre elle"; S.n.c. → "esse enne ci"; S.a.s. → "esse a esse".

### 5.4 Ambiguità da risolvere col contesto
IT-530 cap. (capitolo/capitano/CAP), c. (comma/circa), sec. (secolo/secondo), sett. (settembre/settimana), mar. (martedì/marzo), v. (via/vedi), p. (pagina/piazza), ed. (edizione/editore), s. (san/sud/secondo): decidi dalla parola successiva (cifra, nome proprio, maiuscola). Se non decidi, non espandere.
IT-531 Non espandere abbreviazioni dentro parole ("pres." dentro "pressione"): richiedi confine di parola e punto.

## 6. Sigle

### 6.1 Pronunciate come parola (scrivi con iniziale maiuscola)
IT-601 NATO → Nato, ONU → Onu, INPS → Inps, INAIL → Inail, ISTAT → Istat, UNESCO → Unesco, UNICEF → Unicef, FIAT → Fiat, NASA → Nasa, COVID → Covid, LASER → Laser, RADAR → Radar, IVA → Iva, PIN → Pin, IBAN → Iban, SPID → Spid, RAM → Ram, ROM → Rom, ENEL → Enel, ENI → Eni, RAI → Rai, CONI → Coni, FIFA → Fifa, UEFA → Uefa, OPEC → Opec, USA → Usa. [T] verifica a orecchio la lista.
IT-602 La sillabazione "I V A", "P I N", "R A M", "I B A N" va evitata: in italiano si dicono come parole.

### 6.2 Da sillabare con i nomi delle lettere
IT-610 Alfabeto: A "a", B "bi", C "ci", D "di", E "e", F "effe", G "gi", H "acca", I "i", J "i lunga", K "cappa", L "elle", M "emme", N "enne", O "o", P "pi", Q "cu", R "erre", S "esse", T "ti", U "u", V "vu", W "doppia vu", X "ics", Y "ipsilon", Z "zeta".
IT-611 Esempi: AI → "a i"; IA → "i a"; API → "a pi i"; PDF → "pi di effe"; URL → "u erre elle"; USB → "u esse bi"; CPU → "ci pi u"; GPU → "gi pi u"; HTML → "acca ti emme elle"; CSS → "ci esse esse"; SQL → "esse cu elle"; TTS → "ti ti esse"; SMS → "esse emme esse"; PC → "pi ci"; TV → "ti vu"; CD → "ci di"; DVD → "di vu di"; GPS → "gi pi esse"; VPN → "vu pi enne"; DNS → "di enne esse"; FAQ → "effe a cu"; CV → "ci vu"; UE → "u e"; ONG → "o enne gi"; BCE → "be ci e"; FMI → "effe emme i"; ZTL → "zeta ti elle"; TFR → "ti effe erre"; PNRR → "pi enne erre erre"; SRL → "esse erre elle"; SPA → "esse pi a"; CIE → "ci i e"; ONNX → "o enne enne ics".
IT-612 [T] Confronta "a pi i" (nomi) con "A P I" (lettere separate) a orecchio, perché il modello potrebbe leggere le lettere isolate con la pronuncia sbagliata.
IT-613 Sigla sconosciuta in maiuscolo: applica G-705. Con punti (S.P.A.): sempre sillabata.

### 6.3 Sigle con numeri e misti
IT-620 A4 → "a quattro"; A1 → "a uno"; G7 → "gi sette"; F1 → "effe uno"; B2B → "bi tu bi"; 5G → "cinque gi"; 4K → "quattro cappa"; 3D → "tre di"; MP3 → "emme pi tre"; H2O → "acca due o"; CO2 → "ci o due"; COVID-19 → "Covid diciannove"; iPhone 15 → "iPhone quindici".
IT-621 Wi-Fi → "uai fai"; email e e-mail → "i meil" [T].

## 7. Accenti e ortografia

### 7.1 Accento grave e acuto
IT-701 Accento acuto (é) solo su: perché, poiché, benché, finché, affinché, giacché, cosicché, anziché, nonché, sé, né, ché, e nei composti in -tré (ventitré, trentatré, ...).
IT-702 Tutti gli altri accenti finali sono gravi: à, è, ì, ò, ù.
IT-703 Parole accentate obbligatorie: città, università, qualità, libertà, possibilità, attività, verità, età, felicità, facoltà, società, necessità, difficoltà, responsabilità, realtà, novità, identità, già, là, giù, così, lì, sì, però, può, ciò, perciò, più, gioventù, virtù, tribù, laggiù, cioè, caffè, tè, ahimè, bebè.
IT-704 Monosillabi senza accento: qui, qua, su, fa, sto, sta, va, fu, ho (verbo), tra, fra. Con accento solo gli omografi: dà/da, dì/di, è/e, là/la, lì/li, né/ne, sé/se, sì/si, tè/te.
IT-705 Troncamenti con apostrofo: po', be', mo', e gli imperativi di', da', fa', sta', va'. Non trasformarli in accenti.

### 7.2 Ripristino degli accenti
IT-710 Apostrofo a fine parola → accento: a'→à, e'→è, i'→ì, o'→ò, u'→ù, tranne po', be', mo', di', da', fa', sta', va'. Per le parole in IT-701 usa l'acuto (perche' → perché).
IT-711 Parole senza accento e senza apostrofo, con forma univoca: perche → perché, poiche → poiché, benche → benché, finche → finché, affinche → affinché, nonche → nonché, cioe → cioè, caffe → caffè, cosi → così, piu → più, puo → può, gia → già, citta → città, universita → università, qualita → qualità, liberta → libertà, possibilita → possibilità, attivita → attività, verita → verità, eta → età, felicita → felicità, facolta → facoltà, societa → società, necessita → necessità, difficolta → difficoltà, responsabilita → responsabilità, realta → realtà, novita → novità, identita → identità, giu → giù, gioventu → gioventù, virtu → virtù.
IT-712 NON correggere in automatico le coppie ambigue: e/è, se/sé, si/sì, la/là, li/lì, da/dà, di/dì, ne/né, te/tè, pero (avverbio "però" o albero), papa/papà, ancora/àncora, subito, principi.
IT-713 "qual'è" → "qual è" (senza apostrofo). "un'altro" → "un altro" (maschile senza apostrofo). "un amica" → "un'amica" (femminile con apostrofo).
IT-714 Mantieni le elisioni legittime (l'uomo, dell'anno, c'è, dov'è, com'è, cos'è, quest'anno, quell'uomo, nell'ora, all'una): sono leggibili.
IT-715 Dopo la sostituzione di un accento, non cambiare maiuscola/minuscola della parola originale ("Perche'" → "Perché").

### 7.3 Accento tonico irregolare
IT-720 L'italiano ha accento sulla penultima sillaba per default. Gli errori più probabili sono su parole sdrucciole (accento sulla terzultima), nomi propri, toponimi, cognomi, termini tecnici, prestiti.
IT-721 Tieni un dizionario personale con l'accento scritto sulla sillaba tonica per le parole che senti sbagliate (formato G-804). Esempi di formato: "Pàdova", "Gènova", "Mòdena", "Nàpoli" (aggiungi solo se il modello le sbaglia).
IT-722 [T] Verifica che il modello rispetti l'accento scritto su vocali non finali (tecnica documentata per il russo, non confermata per l'italiano). Usa i caratteri precomposti à è é ì ò ó ù quando esistono.
IT-723 Omografi con accento diverso (àncora/ancòra, càpitano/capitàno, pèsca/pésca, fèrmati/fermàti): non risolverli in automatico senza contesto.

## 8. Prestiti e parole straniere

IT-801 Usa un dizionario di resa per i prestiti frequenti dove la lettura italiana è sbagliata. [T] Esempi da provare: weekend → "uichend"; smartphone → "smartfon"; e-mail → "i meil"; Wi-Fi → "uai fai"; marketing → "màrcheting"; computer e software restano invariati se la lettura va bene.
IT-802 Marchi e nomi: iPhone → "aifon"; WhatsApp → "uotsap"; YouTube → "iutub"; Google → "gugol"; Facebook → "feisbuc"; LinkedIn → "linchedin"; GitHub → "ghitab". [T] da verificare.
IT-803 Frasi intere in inglese dentro testo italiano: segmenta e sintetizza con lang="en" (G-707 opzione B).
IT-804 Non alternare lingua parola per parola.

## 9. Punteggiatura italiana

IT-901 Virgolette « » e "..." → G-211; trattino lungo di dialogo a inizio battuta → rimuovi.
IT-902 Trattini incisi " - " e "—" → virgole.
IT-903 Puntini "..." al massimo uno per frase.
IT-904 Elenco puntato "•" o "-" → pausa con punto.
IT-905 Elenco numerato "1." "2)" → default "uno," "due," (cardinale + virgola), regola fissa.
IT-906 ";" → "." oppure ","; ":" resta.
IT-907 Maiuscola dopo il punto. Enfasi in maiuscolo ("NON") → minuscolo.
IT-908 "/" tra parole: "e/o" → "e o"; alternative → " o "; "barra" solo in URL e percorsi.
IT-909 "#" prima di numero → "numero"; "#parola" → "hashtag parola"; "@nome" → "chiocciola nome".
IT-910 "&" → "e"; "+" tra parole → "più"; "=" → "uguale"; "~" → "circa".

## 10. Falsi positivi da evitare

IT-950 "da 3 a 5 anni" non contiene ordinali: "da tre a cinque anni".
IT-951 "1 a 0" è un risultato: "uno a zero".
IT-952 "20°C" non è un ordinale.
IT-953 "sig.ra" non va trattato come "sig." + "ra".
IT-954 "mario.rossi@gmail.com" non contiene fine frase.
IT-955 "Capitolo 3: 10 cose" non è un orario; richiedi due cifre per i minuti e contesto.
IT-956 "9,30" fuori da contesto orario è un decimale.
IT-957 Parole comuni come "a", "e", "o" isolate non vanno mai trattate come simboli o abbreviazioni.

## 11. Casi di test (input → output atteso)

| # | Input | Output atteso |
|---|---|---|
| 1 | da 3 a 5 anni | da tre a cinque anni |
| 2 | il 1° maggio | il primo maggio |
| 3 | 20°C | venti gradi Celsius |
| 4 | la prof.ssa Bianchi | la professoressa Bianchi |
| 5 | la sig.ra Rossi | la signora Rossi |
| 6 | mario.rossi@gmail.com | mario punto rossi chiocciola gmail punto com |
| 7 | +39 333 1234567 | più trentanove, tre tre tre, uno due tre, quattro cinque sei, sette |
| 8 | 18/11/2026 | diciotto novembre duemilaventisei |
| 9 | 1/5/2026 | primo maggio duemilaventisei |
| 10 | alle 14:30 | alle quattordici e trenta |
| 11 | alle 1:00 | all'una |
| 12 | 1 anno | un anno |
| 13 | 1 ora | un'ora |
| 14 | 1 amica | un'amica |
| 15 | 1 studente | uno studente |
| 16 | € 12,5 | dodici euro e cinquanta |
| 17 | 1 € | un euro |
| 18 | 2.000.000 € | due milioni di euro |
| 19 | 0,50 € | cinquanta centesimi |
| 20 | 15,5% | quindici virgola cinque per cento |
| 21 | 3,14159 | tre virgola uno quattro uno cinque nove |
| 22 | 3,05 | tre virgola zero cinque |
| 23 | 2023 | duemilaventitré |
| 24 | il 23° piano | il ventitreesimo piano |
| 25 | Perche' no? Cosi' e' la vita, citta' e universita'. | Perché no? Così è la vita, città e università. |
| 26 | Tom & Jerry | Tom e Jerry |
| 27 | Ciao (a tutti). | Ciao, a tutti. |
| 28 | 50 km/h | cinquanta chilometri orari |
| 29 | 1 kg | un chilogrammo |
| 30 | 30 m² | trenta metri quadrati |
| 31 | XX secolo | ventesimo secolo |
| 32 | Giovanni XXIII | Giovanni ventitreesimo |
| 33 | 5G | cinque gi |
| 34 | COVID-19 | Covid diciannove |
| 35 | -5 | meno cinque |
| 36 | 10-20 anni | da dieci a venti anni |
| 37 | IVA, PIN, IBAN | Iva, Pin, Iban |
| 38 | API | a pi i |
| 39 | n. 5 | numero cinque |
| 40 | pag. 12 | pagina dodici |
| 41 | 192.168.1.1 | uno nove due punto uno sei otto punto uno punto uno |
| 42 | v2.0.1 | versione due punto zero punto uno |
| 43 | 1/2 | un mezzo |
| 44 | 3/4 | tre quarti |
| 45 | 2-1 (risultato) | due a uno |
