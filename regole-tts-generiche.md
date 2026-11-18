# Regole di normalizzazione TTS: generiche (tutte le lingue)

Pensate per Supertonic 3 (modello che legge i caratteri, senza G2P), ma valide per qualunque TTS che legge il testo così com'è.
Le regole specifiche di una lingua stanno in un file dedicato (es. regole-tts-italiano.md) e hanno la precedenza su queste.

Legenda
- [T] = ipotesi da verificare a orecchio con un confronto A/B prima di adottarla.
- Le regole senza [T] derivano dal comportamento del modello documentato, da bug osservati o dalla grammatica.

---

## 0. Principi

G-001 Il modello legge i caratteri che riceve. Se una parola non si pronuncia come si scrive, riscrivila come si pronuncia.
G-002 Passa sempre la lingua in modo esplicito (codice ISO, es. lang="it"). Usa "na" solo per testo di lingua ignota. Il default automatico equivale al fallback "na".
G-003 Verifica di usare Supertonic 3: la v2 supporta solo en, ko, es, pt, fr.
G-004 Non lasciare cifre al modello. La gestione interna dipende dalla quantità di dati per lingua e può fallire (esempio documentato: ore in polacco). Eccezione solo se un test sulla tua lingua è positivo.
G-005 Normalizza una sola volta, in un solo punto della pipeline, prima del chunking.
G-006 Regole specifiche prima di quelle generiche. Pattern più lunghi prima dei più corti (es. "sig.ra" prima di "sig.").
G-007 Una regola che cerca cifre (n. 5, pag. 12, art. 3) va eseguita prima della conversione dei numeri, altrimenti non scatta mai.
G-008 Ogni regola ha almeno un test (input → output atteso) in un set di regressione da rieseguire a ogni modifica.
G-009 Nei set di caratteri delle regex il trattino va messo alla fine o escapato (\-): `+-à` è un intervallo, non tre caratteri.
G-010 Evita regole che consumano parole comuni (es. la preposizione "a" come suffisso di ordinale): ogni pattern deve richiedere un contesto sufficiente.

## 1. Ordine di esecuzione consigliato

1. Pulizia Unicode e spazi
2. Protezione dei token da non toccare (tag espressivi, se usati)
3. Pulizia struttura (HTML, markdown, link)
4. Abbreviazioni che dipendono da cifre (n., pag., art., cap. + numero)
5. Email, URL, percorsi, versioni, IP
6. Date
7. Orari e durate
8. Valute
9. Unità di misura
10. Percentuali
11. Ordinali, gradi, frazioni, intervalli, operatori
12. Telefoni e codici numerici
13. Decimali
14. Interi
15. Accordi grammaticali dei numeri (genere, articolo)
16. Abbreviazioni restanti
17. Sigle e acronimi
18. Ortografia e accenti
19. Dizionario personale (pronuncia, accenti, parole straniere)
20. Punteggiatura
21. Chunking

Motivi dell'ordine: le date prima dei decimali (18.11.2026), le valute prima dei decimali (12,50 €), telefoni, IP e versioni prima di interi e decimali, abbreviazioni con cifre prima dei numeri.

## 2. Unicode e spazi

G-101 Normalizza in NFC (accenti precomposti).
G-102 Sostituisci spazi speciali (U+00A0, U+202F, U+2009) con spazio normale.
G-103 Rimuovi caratteri a larghezza zero, soft hyphen (U+00AD), caratteri di controllo, BOM.
G-104 Riunisci le parole sillabate a fine riga ("paro-\nla" → "parola").
G-105 A capo singolo dentro una frase → spazio. A capo doppio (paragrafo) → fine frase con punto se manca.
G-106 Ligature (ﬁ, ﬂ) → lettere separate. Apostrofi e virgolette tipografici → ASCII.
G-107 Comprimi spazi multipli. Niente spazio prima della punteggiatura, uno spazio dopo.
G-108 Testo da OCR: correggi apostrofi scambiati per accenti, "l" al posto di "1", trattini spuri.

## 3. Pulizia della struttura

G-201 Rimuovi tag HTML, ma proteggi prima i tag espressivi ammessi (<laugh>, <breath>, <sigh>, ecc.) se li usi.
G-202 Link markdown [testo](url) → testo. URL nudi: vedi sezione 6.
G-203 Rimuovi marcatori markdown (*, _, ~, `, #) senza fondere le parole. `snake_case` → spazio.
G-204 Titoli e voci di elenco puntato: chiudi con un punto, così nasce una pausa.
G-205 Elenchi numerati ("1." "2)" a inizio riga): scegli una lettura fissa (es. cardinale + virgola) e usala sempre.
G-206 Parentesi → incisi con virgole. Evita ",." e ", ,": dopo la sostituzione collassa ",." in "." e ",," in ",". Parentesi vuote: rimuovi.
G-207 Trattini lunghi e " - " usati come incisi → virgola. Trattino di dialogo a inizio battuta → rimuovi.
G-208 Ellissi "…" → "..." (una sola volta, mai quattro o più punti).
G-209 Rimuovi emoji e simboli non pronunciabili, ma solo dopo aver convertito quelli con significato (vedi G-210).
G-210 Simboli con significato: & → "e", @ → "chiocciola" o equivalente, + → "più", = → "uguale", < > → "minore di"/"maggiore di", ± → "più o meno", × → "per", ÷ → "diviso", ~ e ≈ → "circa", → → "poi" o "diventa", § → "paragrafo", © ® ™ → rimuovi, ° → vedi regole di lingua.
G-211 Virgolette: [T] confronta con e senza. Default: rimuovile per 1–3 parole (titoli, nomi), usa virgole attorno alle citazioni lunghe.
G-212 Parole in tutto maiuscolo di 4+ lettere che non sono sigle note: [T] portale in minuscolo o iniziale maiuscola.

## 4. Punteggiatura e prosodia

G-301 Ogni frase termina con . ! ?. Se manca, aggiungi il punto.
G-302 ";" → "." oppure ","; ":" va bene come pausa breve.
G-303 Mai più di un segno finale: "!!!" → "!", "?!" → "?".
G-304 Virgola = pausa breve, punto = pausa lunga. Spezza le frasi oltre circa 25 parole usando virgole o punti.
G-305 Nelle liste usa virgole e la congiunzione prima dell'ultimo elemento.
G-306 Niente sequenze strane: ",." "., " " ." ",,". Spazio dopo la punteggiatura, mai prima.
G-307 Attenzione a: la regola "spazio dopo la punteggiatura" non deve toccare decimali, abbreviazioni, URL o sigle con punti. Applicala dopo averli espansi.
G-308 Il punto isolato in mezzo a un'email o a un dominio diventa pausa di fine frase: espandilo sempre in parole.

## 5. Numeri

G-401 Espandi sempre in parole della lingua.
G-402 Distingui separatore delle migliaia e decimale secondo la convenzione della lingua. Ambiguità: punto + esattamente 3 cifre = migliaia, altrimenti decimale.
G-403 Decimali: fino a 2 cifre come numero, oltre cifra per cifra. Zero iniziale → cifra per cifra.
G-404 Numeri con zero iniziale ("007", "0123") → cifra per cifra.
G-405 Numeri oltre 9 cifre senza separatori → gruppi di 3 cifre, letti cifra per cifra.
G-406 Negativi: "-5" preceduto da spazio o inizio riga e seguito da cifra → "meno cinque". Segno "+" prima di numero → "più".
G-407 Intervalli: "10-20" → "da dieci a venti". Con anni: "1990-2000" → "dal ... al ...".
G-408 Cifra + lettere attaccate (5G, 3D, 4K, A4, B2B, MP3, CO2, H2O, 24h): mappa esplicita, mai lasciare al modello.
G-409 Numeri romani: espandili solo con contesto (secolo, capitolo, papa, re, atto, volume). Senza contesto lascia o pronuncia come lettere.
G-410 Frazioni: 1/2, 3/4 → forme parlate. Se la barra ha tre componenti, probabilmente è una data.
G-411 Telefoni, CAP, codici fiscali, targhe, IBAN, PIN, OTP, seriali: cifra per cifra o lettera per lettera, con una virgola ogni 3 caratteri circa per dare pause.
G-412 Codici lunghi (hash, UUID, token, chiavi): non leggerli. Sostituisci con una parola come "codice", salvo richiesta esplicita.
G-413 Anni a 4 cifre: lettura "come numero" nella lingua. Anni a 2 cifre: soglia fissa (es. 00–49 → 20xx, 50–99 → 19xx).

## 6. Web, file e codici

G-501 Email: spezza parte locale e dominio. "." → "punto", "-" → "trattino", "_" → "trattino basso", "+" → "più", "@" → "chiocciola". Non lasciare punti nudi.
G-502 URL: rimuovi lo schema (https://). Dominio con "punto". Percorsi: "/" → "barra" solo qui. "?" "=" "&" → leggili oppure omettili con regola fissa.
G-503 Estensioni file: ".pdf" → "punto pdf" (sigla letta come lettere o parola, secondo la lista sigle).
G-504 Versioni: "v2.0.1" → "versione due punto zero punto uno".
G-505 Indirizzi IP: cifra per cifra o numero per numero, con "punto".
G-506 @handle e #hashtag: "chiocciola nome", "hashtag parola".
G-507 Codice sorgente, formule, tabelle: non leggerli. Sostituisci con una frase fissa ("codice omesso") oppure salta il blocco.

## 7. Date, orari, valute, unità (struttura generale, lessico per lingua)

G-601 Date numeriche (gg/mm/aaaa, gg-mm-aaaa, gg.mm.aaaa, aaaa-mm-gg) → giorno + mese in parola + anno. Ordine mm/gg solo se il locale lo richiede o se è inequivocabile.
G-602 Mese abbreviato → mese esteso. Giorno della settimana abbreviato → esteso.
G-603 Orari hh:mm e hh.mm, 12h con am/pm, 24h. Durate ("2h 30m") → "due ore e trenta minuti".
G-604 Valute: simbolo prima o dopo, codici (EUR, USD), magnitudini (k, M, mld) → quantità + nome valuta con accordo singolare/plurale. Rispetta la preposizione tra "milioni" e valuta se la lingua la richiede.
G-605 Unità di misura: numero + unità → numero in parole + nome esteso, al singolare solo se il numero è esattamente 1.
G-606 Non espandere simboli di unità isolati (m, g, l, A, V, s, h, t) se non sono preceduti da un numero.
G-607 Maiuscole e minuscole nelle unità sono significative (MB megabyte, Mb megabit; kW e KW).
G-608 Esponenti ² ³ → "quadrato"/"cubo" integrati nel nome (metri quadrati).

## 8. Sigle, acronimi e nomi propri

G-701 Tre categorie, con liste separate: sigle da sillabare, acronimi letti come parola, parole straniere.
G-702 Sillabare: scrivi i nomi delle lettere della lingua di destinazione. [T] confronta "a pi i" con "A P I".
G-703 Acronimi parola: scrivi con iniziale maiuscola (Nato), non tutto maiuscolo.
G-704 Sigle con punti (S.p.A., U.S.A.): togli i punti, poi applica le liste.
G-705 Sigla sconosciuta in tutto maiuscolo, 2–6 lettere: se alterna consonanti e vocali in modo pronunciabile → parola, altrimenti sillabata. Le liste prevalgono.
G-706 Marchi e nomi con grafia irregolare (iPhone, eBay, YouTube, WhatsApp, GitHub, LinkedIn, PlayStation, OpenAI, Nvidia): dizionario di resa fonetica per lingua.
G-707 Parole straniere in testo di un'altra lingua: due opzioni. (A) Respelling nel dizionario. (B) Dividi il testo in segmenti per lingua, sintetizza ogni segmento con il proprio lang e concatena. Non alternare lingua parola per parola.

## 9. Ortografia e accenti

G-801 Ripristina accenti mancanti con dizionario di forme univoche. Non correggere automaticamente le coppie ambigue (es. e/è, se/sé).
G-802 Apostrofo finale usato come accento (e' → è) → accento corretto, con eccezioni di lingua.
G-803 Accento tonico irregolare: tieni un dizionario personale (parola → parola con accento scritto), come nei casi documentati per il russo. Verifica per la tua lingua se il modello rispetta il segno.
G-804 Il dizionario è un file esterno (CSV o JSON): parola, sostituzione, note, contesto.
G-805 Applicazione del dizionario: confini di parola, case-insensitive, parole più lunghe per prime, dopo abbreviazioni e prima della punteggiatura.
G-806 Aggiungi al dizionario solo parole che hai sentito sbagliate, per non gonfiarlo.
G-807 Omografi (stessa grafia, accento diverso): risolvi solo con regole di contesto, oppure lasciali stare.

## 10. Chunking

G-901 Il motore divide già a 300 caratteri (120 per CJK) con 0.3 s di silenzio tra i chunk. Se chunkizzi tu, resta sotto quella soglia.
G-902 Dimensione consigliata dei chunk: 120–220 caratteri. [T] verifica con i tuoi testi.
G-903 Spezza solo a fine frase vera: mai dopo abbreviazioni (dr., A.), iniziali, decimali, URL, versioni.
G-904 Frase troppo lunga: spezza su virgola o prima di una congiunzione (e, ma, che, perché, quando).
G-905 Evita chunk molto brevi: [T] unisci quelli sotto 15–20 caratteri al vicino.
G-906 Un chunk che finisce con virgola dà un'intonazione di continuazione; usalo solo se è voluto.
G-907 Non spezzare dentro parentesi, virgolette o incisi, se si può evitare.
G-908 Silenzio tra chunk: 0.2–0.4 s nella stessa frase logica. [T] 0.6–0.8 s tra paragrafi.
G-909 Il chunking opera sul testo già normalizzato.
G-910 Il testo normalizzato deve essere stabile: rinormalizzare l'output non deve cambiarlo (idempotenza). Aggiungi un test.

## 11. Parametri e collaudo

G-1001 Fissa lang, voce, steps, speed e silenzio, e cambia un parametro alla volta nei confronti.
G-1002 Steps: range tipico 5–12; più alto non è sempre meglio. Speed: default 1.05; [T] 0.95–1.0 per testi densi.
G-1003 Prova tutte e dieci le voci (M1–M5, F1–F5) su un set fisso di frasi.
G-1004 Collaudo oggettivo: sintetizza, trascrivi con un ASR (es. Whisper) e confronta con il testo atteso, per scoprire parole saltate o ripetute.
G-1005 Le parole che l'ASR trascrive diversamente in modo ricorrente sono candidate per il dizionario.
G-1006 Se un chunk ha ripetizioni o salti: riprova con più step, con un chunk più corto o riscrivendo i caratteri rari.
G-1007 Nomina i file audio con i parametri usati (lang, voce, steps, speed) per riascoltare e confrontare.
G-1008 Il set di regressione include casi per ogni regola, più casi "negativi" (frasi che NON devono cambiare).
