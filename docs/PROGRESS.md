# Stato del progetto

## Adesso

**Fase 0: chiusa** (tag `v0.1.0`). Il repository è pubblico per decisione del committente (DEC-019).

| Task | Stato |
|---|---|
| 0.1 Hook, `dev`, tracciabilità | Fatto. Mancano le regole di `.claude/settings.json`, a cura del committente |
| 0.2 Soluzione e test di architettura | Fatto |
| 0.3 Versioni e licenze | Fatto. PDFsharp sostituito (DEC-015) |
| 0.4 `scripts/verify` | Fatto, con autotest di ogni controllo |
| 0.5 CI | Linux verde il 23/12/2026 (108 secondi). Windows verde sulla pull request n. 1 (5 minuti) |
| 0.6 Accesso simulato | Fatto |
| 0.7 Dati sintetici | Fatto |
| 0.8–0.11 Prove tecniche | Fatte, ADR 0001–0004 |

**Fase 1, blocco 1a: fatto.** Schema con migrazioni, permessi SQL dei due account, guardia su ogni scrittura, audit, matrice dei ruoli, pagine di errore, intestazioni di sicurezza, controllo dell'origine, health check. Prima pagina vera: `/elenchi/reparti`, senza stile fino al blocco 1d.

**Fase 1, blocco 1b: fatto**, con procedura guidata e modalità silenziosa. Eseguibile unico con comandi `install`, `verify`, `uninstall` e opzione `--plan`; database creato o affidato al DBA con lo stesso script; HTTPS, reindirizzamento, Extended Protection, permessi minimi, Registro eventi, attività pianificata; 13 controlli finali, ognuno provato con un guasto.

**Fase 1, blocchi 1c-1f: fatti.** Pannello di amministrazione, aspetto e temi, strumenti ed elenchi, responsabili.

Verifica indipendente di §13.3 sulla Fase 1, fatta il 23/12/2026: 8 difetti seri e 8 minori, tutti corretti con un test ciascuno (DEC-032…035).

**Fase 2: chiusa** (tag `v0.3.0`), unita in `main` con la pull request n. 3. Registrazione con PDF obbligatorio, consultazione, annullo, contatori. Verifica indipendente di §13.3 fatta il 23/12/2026: 4 difetti seri e 7 minori, tutti corretti.

**Fase 1: chiusa** (tag `v0.2.0`), unita in `main` con la pull request n. 2.

**Fase 3: chiusa** (tag `v0.4.0`), unita in `main` con la pull request n. 4. Scadenziario, promemoria, riepilogo del lunedì, avviso di strumento non idoneo, coda con nuovi tentativi, pagine Regole, Posta e Invii, password di posta cifrata. Provata con un server di posta finto: nessun invio vero. Verifica indipendente di §13.3 fatta il 23/12/2026: 4 difetti seri e 7 minori, tutti corretti.

**Fase 4: chiusa** (tag `v0.5.0`), unita in `main` con la pull request n. 5. Export di elenco, scadenziario, storico ed elenco per responsabile in Excel, PDF e CSV; export massivo con condizioni libere, scelta di righe e colonne e modelli; scheda dello strumento in PDF; testi dei documenti dal pannello. Verifica indipendente di §13.3 fatta il 23/12/2026: 3 difetti seri e 10 minori, tutti corretti tranne uno estetico (una nota più lunga di una pagina può lasciare una pagina quasi vuota nel PDF).

**Analisi delle Fasi 1-3**, il 23/12/2026: codice, interfaccia, sicurezza, manuali. Difetti corretti insieme alla Fase 4; il resto è in `BACKLOG.md`.

**Fase 5: chiusa** (tag `v0.6.0`), unita in `main` con la pull request n. 6, provata solo con dati sintetici. Prova a vuoto, import ripetibile con documenti, rapporto in Excel con errori e quadratura, due attività pianificate a richiesta. Formato in [FORMATO-IMPORT.md](FORMATO-IMPORT.md), esempio in `samples/import`. Resta aperto FR-053: serve lo schema dell'export (D6, prova HW-8). Verifica indipendente di §13.3 fatta il 23/12/2026: 3 difetti seri e 11 minori, tutti corretti.

**Fase 6: chiusa** (tag `v0.7.0`), unita in `main` con la pull request n. 7. Setup: `update`, `rollback`, `attach`, `activate`, `configure`, `move-database`, anche dalla procedura guidata (DEC-062…069), provati su IIS con interruzioni forzate. Panoramica con le impostazioni da completare, misure confrontate con le precedenti, verifica ASVS (`asvs.md`), manuale operativo completo.

Verifica indipendente di §13.3 fatta il 23/12/2026: 8 difetti seri e 11 minori, tutti corretti.

**La 1.0** aspetta le prove `hw` del committente, prima di tutto HW-9 (passaggio su una seconda VM).

**Più certificati per taratura: chiusa** (tag `v0.8.0`), unita in `main` con la pull request n. 8 (DEC-074, DEC-075). È il primo dei requisiti emersi dall'analisi del vecchio applicativo.

**Richieste dell'ufficio: chiuse** (tag `v0.9.0`), unite in `main` con la pull request n. 9. Ricerca libera (DEC-076), prestiti e rintracciabilità (DEC-077), numero progressivo (DEC-078). La CI prova anche un server senza IIS e senza Hosting Bundle: Setup installa tutto da solo.

**Robustezza: chiusa** (tag `v0.10.0`), unita in `main` con la pull request n. 10 (DEC-079…081). Il sito riparte da solo dopo arresti, riavvii e interruzioni di SQL Server; una sorveglianza sostituisce il processo che non risponde.

**Interfaccia: chiusa** (tag `v0.11.0`), unita in `main` con la pull request n. 11 (DEC-082, DEC-083). Conferma della riassegnazione in blocco, tarature una dopo l'altra, pagine degli elenchi, intervallo dei tipi.

**Seconda verifica su tutto l'applicativo:** chiusa (tag `v0.12.0`), pull request n. 12 (DEC-084…086). Tre analisi indipendenti: attacco al sito, sicurezza di installazione e processi, qualità ed efficienza del codice. Nessun difetto grave, nessun risultato sbagliato e nessun dato perso. Corretti i difetti confermati; ogni comportamento importante che non aveva un test ora ce l'ha. Documentati i permessi su SQL Server.

**Numero riservato:** chiusa (tag `v0.13.0`), pull request n. 13 (DEC-087). Più persone registrano tarature insieme senza rifiutarsi a vicenda.

**Hosting Bundle:** chiusa (tag `v0.14.0`), pull request n. 14 (DEC-088). Se manca, Setup propone di scaricarlo da Microsoft. La CI prova un server vuoto nei due modi: con il file accanto e scaricandolo.

**Interfaccia, seconda parte:** chiusa (tag `v0.15.0`), pull request n. 15 (DEC-089…091). PDF conservati dopo un errore, registro modifiche in italiano, elenchi leggibili in finestre strette.

**Dimostrazione:** dati inventati e percorso per mostrare l'applicativo (DEC-092), in [DEMO.md](DEMO.md).

**Interfaccia, terza parte:** scritta sul branch `feat/ux-3`, versione 0.16.0 (DEC-093…100). Tutte le pagine riviste dal vivo a 1366×768: ricerca rapida, elenchi compatti, scheda con le tarature in vista, registrazione in una schermata, export più diretto, pannello che dice che cosa fare.

**Sicurezza verso il dominio:** scritta sul branch `fix/domain-security` (DEC-101, DEC-102). Analisi dal punto di vista di chi attacca, guida per l'IT in [SICUREZZA-DOMINIO.md](SICUREZZA-DOMINIO.md), sei prove in più da fare in un dominio vero (HW-12…HW-17).

**Rifinitura dopo la prova d'uso:** scritta sul branch `feat/ux-4`, versione 0.17.0 (DEC-108…114). Quattro ruoli hanno provato il sito senza manuale. Pagina iniziale con tutta l'azienda, stampe e PDF da consegnare, registro modifiche che risponde per codice, messaggi che dicono che cosa è successo.

**Robustezza, seconda parte:** scritta sul branch `test/robustness`, versione 0.18.0 (DEC-115…117). Guasti di ogni tipo su processo, database, IIS, orologio, file e posta, con persone finte al lavoro: 3.321 tarature confermate in 25 minuti e 375 durante 21 arresti forzati, tutte presenti una volta sola con i loro PDF. Nove difetti corretti. La prova si ripete con `scripts/soak.ps1`.

**SQL Server con utente e password:** scritta sul branch `feat/sql-login`, versione 0.19.0 (DEC-103…107). Per un'istanza fuori dal dominio. Provata su IIS con un'istanza locale; resta da provare con un server remoto e un certificato verificato.

**Server perso e posta:** scritta sul branch `fix/mail-and-recovery`, versione 0.20.0 (DEC-118, DEC-119). Server ricostruito dal solo database in 24 secondi, con dati, PDF e posta uguali a prima. Corretto un difetto: su un server senza Internet la posta cifrata rifiutava anche un certificato buono.

**Active Directory, seconda analisi:** scritta sul branch `test/directory`, versione 0.21.0 (DEC-120…122). Nessuna via per ottenere diritti sul dominio, ruoli o credenziali. Un domain controller che non risponde ferma una richiesta al massimo 15 secondi, prima 4 minuti. La lettura della directory si prova su GitHub contro un dominio inventato; quello vero resta da provare.

**Qualità, velocità e sicurezza:** unite con la pull request n. 26, versione 0.22.0 (DEC-124, DEC-128, DEC-132, DEC-136). Quattro analisi indipendenti: dati, pagine, Setup, sicurezza del sito. Registro modifiche per autore da 616 a 8 millisecondi, con un indice nuovo. Prima visita da 352 a 148 KB. Setup rifiuta un secondo comando mentre uno è al lavoro. Nessuna vulnerabilità grave.

**Accesso senza credenziali:** `scripts/test-signin.ps1` prova a entrare nel pacchetto vero installato su IIS, a ogni richiesta verso `main`. Nessuno entra.

**Finestre di Setup:** rifatte in WPF, unite con la pull request n. 28, versione 0.23.0 (DEC-137). Il motore non cambia. Una prova preme i pulsanti e installa davvero su IIS; un'altra controlla su ogni pagina contrasto, tastiera, nomi per i lettori di schermo e testi tagliati. Da provare in una vera sessione di Desktop remoto.

**Rilascio su GitHub:** unito con la pull request n. 29, versione 0.23.1 (DEC-138), pubblicata. Licenze dentro il pacchetto, SBOM esatto, nessun percorso della macchina di sviluppo. Provato anche l'aggiornamento diretto dalla 0.15.0 alla 0.23.0.

**Grafica del sito:** unita con la pull request n. 30, versione 0.24.0 (DEC-139), pubblicata. Approvata dal committente sulle immagini e su una copia dal vivo.

**Lavori rimasti nei documenti:** chiusi nella versione 0.24.1, uscita con la 0.25.0. Schema non adatto segnalato (DEC-140), confronto visivo di pagine e PDF (DEC-141), logo danneggiato provato. Ciò che resta dipende dal dominio ([TODO-HW.md](TODO-HW.md)) o da risposte del committente ([DOMANDE.md](DOMANDE.md)).

**Prestiti:** chiusi (tag `v0.25.0`), uniti in `main` con la pull request n. 32 (DEC-142, DEC-143). A chi e rientro previsto, con i ritardi in evidenza. Una prova installa su IIS con un certificato wildcard.

**Prima installazione in un dominio vero**, fatta dal committente il 28/12/2026 con la 0.25.0: installata, un amministratore entra con Kerberos. Serviva un intervento a mano su IIS, che la 0.26.0 fa da sola (DEC-144). Dalla prova vengono anche i due soli gruppi (DEC-146), le attenzioni che si possono accettare (DEC-145) e le date in gg/mm/aaaa (DEC-147). Pull request n. 33. Con la 0.26.0 l'installazione da zero funziona senza interventi a mano.
**Ricerca tollerante e responsabile nel modulo:** scritti sul branch `feat/search`, versione 0.27.0 (DEC-148…150, DEC-153). Con loro le correzioni nate da un'analisi esterna del 28/12/2026: limite comune per Active Directory (DEC-151), numeri riservati (DEC-152), nome breve del dominio, logo JPEG, chiavi della password di posta. Pull request n. 34.
**Release compilata da GitHub:** branch `feat/release-on-github` (DEC-154). Resta da ottenere il certificato per firmare Setup.

**Prova su un server:** la guida è in [PROVA-SERVER.md](PROVA-SERVER.md), con e senza dominio.

**Prossimo passo:** la prova nel dominio, e le risposte del committente a D16, D19 e D20 in [DOMANDE.md](DOMANDE.md), prima dell'import definitivo.

Verificato il 23/12/2026: `scripts/verify` verde anche su un clone pulito in modalità CI, su Windows. Verifica indipendente di §13.3 fatta lo stesso giorno sulla pull request n. 1: 2 difetti seri e 12 minori. Corretti tutti tranne uno, la disinstallazione che non distingue ciò che Setup ha creato: si chiude con il diario del blocco 1b.

## Macchina di sviluppo

Windows Server 2025, **non in dominio**. IIS (sito predefinito spento), SQL Server 2019 Express `TIDEV1` e `TIDEV2` senza aggiornamenti cumulativi e senza ascolto in rete, .NET SDK 10.0.405, PowerShell 7.6.11, Git, GitHub CLI con accesso del committente, gitleaks in `C:\Tools\gitleaks`.

## Da rivedere (sicurezza)

Nulla in sospeso. Le due note della Fase 0 sono chiuse il 24/12/2026:

- **Logo decodificato da `SkiaSharp`:** lo carica solo un amministratore, e prima se ne controllano firma, peso e dimensioni. Una prova lo danneggia dopo l'intestazione in centinaia di modi: i documenti si creano sempre.
- **Gruppi dei ruoli:** sono nel database da FR-066, tranne quello degli amministratori, che si cambia solo con Setup.

## Sessioni

| Data | Fatto |
|---|---|
| 23/12/2026 | Fase 0 dall'installazione degli strumenti alle prove tecniche |
| 23/12/2026 | Repository pubblico (DEC-019), primo push di `dev`, blocco 1a |
| 23/12/2026 | Merge della Fase 0 (`v0.1.0`). Blocchi 1b-1f su `dev`, pull request n. 2 in bozza |
| 23/12/2026 | Merge della Fase 1 (`v0.2.0`) e della Fase 2 (`v0.3.0`). Fase 3 su `feat/3-mail` |
| 23/12/2026 | Merge della Fase 3 (`v0.4.0`) e della Fase 4 (`v0.5.0`). Fase 5 su `feat/5-import` |
