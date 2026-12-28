# Verifica di sicurezza OWASP ASVS 5.0.0, livello 2

Autovalutazione del 23/12/2026 sul codice della versione 0.7, fatta da chi ha scritto il codice: non sostituisce una verifica esterna. I numeri sono quelli di ASVS 5.0.0. Le prove citate con SEC e FR sono test automatici (`scripts/verify.ps1`, tracciati con `[Trait("Req", …)]`).

| Esito | Significato |
|---|---|
| Sì | Fatto e provato, o proprietà del framework usato senza eccezioni |
| In parte | Resta qualcosa: vedi l'ultima sezione |
| No | Non applicabile, con il motivo |

## V1. Codifica e sanificazione

| Voci | Esito | Come |
|---|---|---|
| 1.1.1, 1.1.2, 1.2.1–1.2.3, 1.3.3, 1.3.5 | Sì | Razor codifica ogni testo all'uscita; `Html.Raw`, script e stili in linea sono vietati da un test (SEC-06). Il foglio di stile nasce da colori convalidati (SEC-19) |
| 1.2.4 | Sì | Solo query con parametri; campi e operatori da un elenco chiuso (SEC-05) |
| 1.2.5 | Sì | Il sito non lancia programmi. Setup li avvia con argomenti separati, senza shell, dopo aver convalidato le risposte |
| 1.2.6 | Sì | Valori LDAP con escape RFC 4515 (SEC-05) |
| 1.2.9 | Sì | Nessun testo dell'utente entra in un'espressione regolare |
| 1.3.2, 1.3.7, 1.3.10 | Sì | Nessun codice, modello o formato costruito da testo dell'utente |
| 1.3.4 | Sì | SVG non accettati (SEC-09) |
| 1.3.6 | Sì | Server SQL e di posta solo con suffissi e porte ammessi da Setup (SEC-16) |
| 1.3.11 | Sì | I messaggi li compone la libreria di posta; un a capo negli indirizzi è rifiutato |
| 1.4.1–1.4.3 | Sì | Codice gestito. La decodifica del logo usa SkiaSharp, solo dopo il controllo di firma e dimensioni |
| 1.5.1, 1.5.2 | Sì | Nessun XML dall'utente. JSON solo verso tipi noti; nel file di risposte un campo sconosciuto è rifiutato |
| 1.2.7, 1.2.8, 1.3.1, 1.3.8, 1.3.9 | No | Niente XPath, LaTeX, editor HTML, JNDI, memcache |

## V2. Convalida e logica

| Voci | Esito | Come |
|---|---|---|
| 2.1.1–2.1.3 | Sì | Regole in `BRIEF.md` §5, limiti in §4 e SEC-14 |
| 2.2.1–2.2.3 | Sì | Convalida nei casi d'uso, non nelle pagine, e vincoli nel database |
| 2.3.1, 2.3.3 | Sì | Ogni scrittura è una transazione con il suo registro; una taratura e i suoi PDF si salvano insieme |
| 2.3.2, 2.4.1 | Sì | Limiti per utente su caricamenti, moduli di taratura, export, ricerche e prove di connessione; per Active Directory anche uno per tutto il sito (SEC-14, DEC-151) |
| 2.3.4 | Sì | Controllo di concorrenza sulle modifiche, un solo responsabile attivo garantito dal database, doppio invio riconosciuto |

## V3. Browser

| Voci | Esito | Come |
|---|---|---|
| 3.2.1, 3.4.4 | Sì | `nosniff` ovunque; gli allegati diversi dai PDF si scaricano sempre (SEC-07) |
| 3.2.2 | Sì | Gli script scrivono solo testo |
| 3.3.1–3.3.4 | Sì | Un solo cookie, `__Host-`, `Secure`, `HttpOnly`, `SameSite=Strict` |
| 3.4.1 | In parte | HSTS di un anno su tutte le risposte dell'applicativo. La prima risposta di IIS, 401, non lo contiene |
| 3.4.2 | Sì | Nessuna intestazione CORS |
| 3.4.3, 3.4.5, 3.4.6 | Sì | CSP senza eccezioni, `object-src` e `base-uri` a `none`, `frame-ancestors 'none'`, Referrer-Policy |
| 3.5.1, 3.5.3 | Sì | Token e controllo dell'origine su ogni scrittura (SEC-04). Con GET si scrive una cosa sola: aprire il modulo di una taratura riserva un numero. Altri siti non possono farlo, e ha un limite per persona (DEC-136, DEC-152) |
| 3.5.4 | Sì | Un nome dedicato, richiesto da Setup |
| 3.7.1, 3.7.2 | Sì | Solo HTML e librerie mantenute, servite in locale. Nessun reindirizzamento verso altri siti |
| 3.5.2, 3.5.5 | No | Nessun uso di preflight o `postMessage` |

## V4. Servizi web

| Voci | Esito | Come |
|---|---|---|
| 4.1.1 | Sì | Tipo e codifica dichiarati in ogni risposta |
| 4.1.2 | Sì | Solo il sito per gli utenti reindirizza da HTTP |
| 4.1.3 | Sì | Nessuna intestazione di proxy viene letta |
| 4.2.1 | Sì | IIS e ASP.NET Core sulla stessa macchina, senza proxy; GET con contenuto rifiutate |
| 4.3.1, 4.3.2, 4.4.1–4.4.4 | No | Niente GraphQL e WebSocket |

## V5. File

| Voci | Esito | Come |
|---|---|---|
| 5.1.1 | Sì | `BRIEF.md` SEC-07 e SEC-09, `FORMATO-IMPORT.md` |
| 5.2.1, 5.2.2 | Sì | Limite, estensione e firma iniziale. Il contenuto del PDF non viene interpretato |
| 5.2.3 | No | Nessun archivio compresso accettato |
| 5.3.1, 5.3.2 | Sì | I file stanno nel database, mai in una cartella del sito. Nell'import i percorsi si cercano in un elenco: non possono uscire dalla cartella |
| 5.4.1, 5.4.2 | Sì | Il nome del file è codificato dal framework |
| 5.4.3 | In parte | Nessuna scansione antivirus sul server: rischio dichiarato in `BRIEF.md` |

## V6. Autenticazione

L'applicativo non ha password proprie: l'identità la dà Windows con Kerberos.

| Voci | Esito | Come |
|---|---|---|
| 6.1.3, 6.3.4 | Sì | Un solo modo di entrare. L'accesso simulato non è nel pacchetto e in produzione impedisce l'avvio (SEC-03) |
| 6.3.2 | Sì | Nessun account predefinito |
| 6.8.2 | Sì | I ticket li convalida Windows; la Protezione estesa li lega alla connessione TLS |
| 6.1.1, 6.3.1, 6.3.3 | No | Blocco degli account e secondo fattore dipendono dal dominio |
| 6.1.2, 6.2.1–6.2.12, 6.4.1–6.4.4, 6.5.1–6.5.5, 6.6.1–6.6.3, 6.8.1, 6.8.3, 6.8.4 | No | Password, recupero, codici e provider di identità non esistono qui |

## V7. Sessioni

| Voci | Esito | Come |
|---|---|---|
| 7.2.1–7.2.4 | Sì | Nessuna sessione applicativa: l'identità arriva con la connessione e il ruolo si calcola a ogni richiesta |
| 7.4.2 | In parte | Chi perde l'account o il gruppo può continuare finché vale il suo ticket Kerberos, di solito 10 ore |
| 7.1.1–7.1.3, 7.3.1, 7.3.2, 7.4.1, 7.4.3–7.4.5, 7.5.1, 7.5.2, 7.6.1, 7.6.2 | No | Durata e chiusura della sessione sono quelle di Windows: si esce uscendo da Windows |

## V8. Autorizzazioni

| Voci | Esito | Come |
|---|---|---|
| 8.1.1, 8.1.2 | Sì | Matrice ruolo per operazione in `PROGETTAZIONE.md` §5.3 e nei test |
| 8.2.1–8.2.3, 8.3.1 | Sì | Ogni caso d'uso controlla il permesso; la matrice è provata con richieste dirette (SEC-02). I modelli di export privati si leggono solo se propri |
| 8.4.1 | No | Una sola azienda |

## V9, V10 e V17

Non applicabili: nessun token autonomo, nessun OAuth o OpenID Connect, nessun WebRTC.

## V11. Crittografia

| Voci | Esito | Come |
|---|---|---|
| 11.1.1, 11.1.2 | In parte | Chiavi e algoritmi descritti in `DECISIONI.md` e Allegato C.1; manca un documento unico con i tempi di sostituzione |
| 11.2.1–11.2.3, 11.3.1–11.3.3 | Sì | Solo Data Protection di .NET e DPAPI: cifratura autenticata, algoritmi sostituibili |
| 11.4.1, 11.4.3 | Sì | SHA-256 |
| 11.5.1 | Sì | Generatore crittografico di .NET per token e identificativi |
| 11.6.1 | Sì | Certificati del committente; Setup non ne crea |
| 11.4.2, 11.4.4 | No | Nessuna password di utenti |

## V12. Comunicazioni

| Voci | Esito | Come |
|---|---|---|
| 12.1.1, 12.2.1 | Sì | Solo HTTPS. Setup spegne TLS 1.0 e 1.1 sull'indirizzo del sito, qualunque cosa dica Windows |
| 12.1.2 | In parte | Gli algoritmi sono quelli abilitati in Windows Server 2025: li governa la baseline del committente |
| 12.2.2 | No | Sito interno: certificato della CA aziendale |
| 12.3.1–12.3.4 | Sì | SQL, posta e LDAP cifrati con certificato o firma verificati. Le eccezioni le concede solo Setup e restano segnalate (SEC-12) |
| 12.1.3 | No | Nessun certificato client |

## V13. Configurazione

| Voci | Esito | Come |
|---|---|---|
| 13.1.1 | Sì | `operativita.md` §3 |
| 13.2.1–13.2.3 | Sì | gMSA senza password. In alternativa, per scelta del committente, due utenti di SQL Server con password casuali, sostituibili con `sql-passwords`. Diritti minimi verificati da Setup, che rifiuta un utente con più diritti (SEC-11) |
| 13.2.4, 13.2.5 | Sì | Destinazioni ammesse in `host.json`, che il sito non può modificare |
| 13.3.1, 13.3.2 | Sì | Password di posta, cifrata e leggibile solo dai due account (SEC-17). Password di SQL Server, se si usano, cifrate con DPAPI, ciascuna leggibile da un solo account (SEC-11). Scansione dei segreti a ogni commit |
| 13.4.1–13.4.3 | Sì | Il pacchetto contiene solo i file pubblicati, controllati per impronta; nessun elenco di cartelle, nessuna modalità di debug |
| 13.4.4 | Sì | TRACE rifiutato |
| 13.4.5 | Sì | I controlli di stato rispondono solo al server stesso (SEC-13) |

## V14. Protezione dei dati

| Voci | Esito | Come |
|---|---|---|
| 14.1.1, 14.1.2, 14.2.4 | In parte | Dati personali e attributi letti da Active Directory in `BRIEF.md` §5.5 e §6; i tempi di conservazione aspettano il committente (D8, D14) |
| 14.2.1 | In parte | Negli indirizzi delle pagine ci sono i filtri di ricerca, che possono contenere il nome cercato. Nessun segreto |
| 14.2.2, 14.3.2 | Sì | `no-store` su tutte le pagine; copie temporanee dei file eliminate alla fine |
| 14.2.3 | Sì | Nessuna risorsa o servizio esterno |
| 14.3.1, 14.3.3 | Sì | Il browser conserva solo l'ultimo filtro e la scelta delle righe, fino alla chiusura della scheda |

## V15. Codice e architettura

| Voci | Esito | Come |
|---|---|---|
| 15.1.1, 15.2.1 | In parte | Ogni verifica si ferma su un componente con vulnerabilità note o fuori supporto. I tempi di correzione dopo il rilascio li decide il committente |
| 15.1.2 | Sì | SBOM CycloneDX in ogni pacchetto. Il pacchetto è compilato da GitHub, con l'attestazione di provenienza (DEC-154) |
| 15.1.3, 15.2.2 | Sì | Export, caricamenti e ricerche elencati e limitati (SEC-14), a memoria costante |
| 15.2.3 | Sì | Il pacchetto è controllato: niente test né codice di sviluppo (SEC-03) |
| 15.3.1, 15.3.3 | Sì | Le pagine ricevono modelli con i soli campi previsti |
| 15.3.2, 15.3.5–15.3.7 | Sì | Nessuna richiesta segue reindirizzamenti; tipi stretti; parametri letti da un solo punto |
| 15.3.4 | No | Nessun proxy |

## V16. Log ed errori

| Voci | Esito | Come |
|---|---|---|
| 16.1.1, 16.2.1–16.2.4 | Sì | `operativita.md` §8: file JSON con orario e fuso, registro modifiche, Registro eventi |
| 16.2.5 | Sì | Mai segreti né contenuto dei documenti |
| 16.3.1 | In parte | Gli accessi riusciti e falliti li registrano Windows e IIS, non l'applicativo |
| 16.3.2–16.3.4 | Sì | Accessi negati, impostazioni, annulli e interventi di Setup nel Registro eventi (SEC-10) |
| 16.4.1, 16.4.2 | Sì | Valori codificati; registro modifiche in sola aggiunta per gli account del servizio |
| 16.4.3 | In parte | Gli eventi sono pronti per il SIEM: la raccolta è del committente |
| 16.5.1–16.5.3 | Sì | Errori con il solo codice di riferimento; se un controllo non può decidere, rifiuta (SEC-13) |

## Che cosa resta, e a chi

| Voce | Che cosa | Chi |
|---|---|---|
| 5.4.3 | Antivirus sui PC che aprono i PDF, analisi dello storico prima dell'import | Committente |
| 7.4.2 | Per togliere subito l'accesso: disattivare l'account **e** chiudere le sue sessioni di Windows | Committente |
| 11.1.1 | Tempi di sostituzione del certificato e della password di posta | Committente |
| 12.1.2 | Baseline di Windows Server 2025 per gli algoritmi TLS | Committente |
| 14.1.1 | Tempi di conservazione di mail, registro e dati personali (D8, D14) | Committente |
| 15.1.1 | Tempi per applicare le correzioni di sicurezza. Proposta: 7 giorni se critiche, 30 per le altre | Committente |
| 16.3.1, 16.4.3 | Raccolta nel SIEM del registro Sicurezza, dei log di IIS e degli eventi `ToolsInventory` | Committente |
| Kerberos, gMSA, Protezione estesa | Provati solo nella configurazione: la prova reale è in `TODO-HW.md` (HW-2, HW-3, HW-5) | Prova in dominio |
