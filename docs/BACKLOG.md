# Backlog

Dettaglio di Fase 0 e Fase 1. Le fasi 2–6 restano quelle di §11 del brief e si scompongono all'avvio di ciascuna.

Un task è chiuso quando `scripts/verify` è verde e i test dichiarano gli ID coperti.

## Fase 0. Fondamenta

| # | Task | Chiuso quando | Dipende da |
|---|---|---|---|
| 0.1 | Controlli di §13.2, `dev`, hook `pre-commit` e `pre-push`, file di tracciabilità | Un push su `main` e un segreto finto vengono bloccati | B2, B3, B4, B5 |
| 0.2 | Soluzione, progetti, `Directory.Packages.props`, lockfile, avvisi come errori, test di architettura | Una dipendenza vietata fa fallire il test | 0.1 |
| 0.3 | `allowed-components.json`, licenze e versioni di **tutte** le righe dell'Allegato D, transitive comprese; `THIRD_PARTY.md` | Un pacchetto fuori elenco e uno 0.x fanno fallire `verify` | 0.2 |
| 0.4 | `scripts/verify.ps1` completo: formato, build, test, copertura, audit, gitleaks, licenze, versioni, tracciabilità, colori diretti | Ogni controllo ha un caso che lo fa fallire | 0.3 |
| 0.5 | CI: Linux con SQL Server 2019 in container; Windows per le pull request verso `main`. Action fissate al commit | Verde su entrambe | 0.4 |
| 0.6 | `DevAuth`, directory simulata, pagina vuota protetta | 401, 403 e 200 secondo il ruolo; l'assembly manca dal pacchetto; avvio rifiutato in `Production` | 0.2 |
| 0.7 | Generatore di dati sintetici con seme fisso: 5.000 strumenti, 50.000 tarature | Due esecuzioni producono gli stessi dati | 0.2 |
| 0.8 | Prova: regola di stato su SQL Server, uguaglianza con C# e tempi. Connessione reale senza i pacchetti Entra ID | Nessuna differenza; NFR-01 rispettato o ripiego adottato; ADR | 0.5, 0.7 |
| 0.9 | Prova: PDF di 2.000 righe e XLSX di 10.000 righe con logo | Tempi entro NFR-03; ADR | 0.7 |
| 0.10 | Prova: documento da 25 MB in streaming | Memoria del processo stabile durante lettura e scrittura; ADR | 0.5 |
| 0.11 | Prova: Setup minimo che pubblica un sito IIS | Sito raggiungibile sul runner; ADR | 0.5 |

Le prove 0.8–0.11 sono indipendenti tra loro.

## Fase 1. Installazione, amministrazione di base, strumenti e responsabili

La fase è ampia: si divide in sei blocchi. Il primo contiene le basi che FR-064, FR-066 e FR-068 danno per scontate; poi si segue l'ordine del brief.

| Blocco | Contenuto | ID |
|---|---|---|
| 1a. Basi. **Fatto il 23/12/2026** | Schema, `ops.Installation` con guardia, intercettore di audit, casi d'uso con permessi, pagine di errore, intestazioni di sicurezza, health check | FR-060 e FR-061 (motore), SEC-02, SEC-04, SEC-05, SEC-06, SEC-10, SEC-13 |
| 1b. Setup. **Fatto il 23/12/2026** | Sorgente e scrittura nel Registro eventi (SEC-10, SEC-15), cartelle di chiavi e log, binding dedicato per `/health`, motore a passi, `install`, `verify`, script per il DBA, permessi SQL, integrità del pacchetto | FR-070, FR-075, SEC-01, SEC-03, SEC-11, SEC-12, SEC-18 |
| 1c. Pannello. **Fatto il 23/12/2026** | Connessione SQL, ruoli, manutenzione, panoramica, pagina di audit | FR-064, FR-066, FR-067, FR-063, FR-061, SEC-15, SEC-16 |
| 1d. Aspetto. **Fatto il 23/12/2026**, resta il confronto visivo con immagini di riferimento | Generatore di palette, versioni, anteprima, tema personale | FR-068, FR-069, SEC-09, SEC-19 |
| 1e. Strumenti. **Fatto il 23/12/2026** | Catalogo dei campi, elenco, moduli, condizione, elenchi gestiti, scheda | FR-001, FR-002, FR-003, FR-004, FR-005 |
| 1f. Responsabili. **Fatto il 23/12/2026** | Escape dei valori LDAP (SEC-05), persone, ricerca AD, assegnazioni, blocco, "I miei strumenti", allineamento giornaliero | FR-010, FR-011, FR-012, FR-013, FR-014 |

1e e 1f usano le variabili di aspetto di 1d. **La prova `hw` di Kerberos con gMSA va chiesta appena chiuso 1b**, non a fine fase: con la VM in dominio si può fare lì, previa conferma (DEC-014). È il rischio che può cambiare di più il progetto.

## Emerso dalle analisi del 23/12/2026

Quattro analisi sulle Fasi 1-3 (codice, interfaccia, sicurezza, manuali). I difetti sono corretti; qui restano i punti da fare o da decidere.

I punti su Setup sono stati chiusi con la Fase 6 (DEC-062…DEC-069).

**Robustezza, richiesta dal committente il 23/12/2026, prima dell'interfaccia:** il sito deve ripartire sempre da solo.

| # | Da fare |
|---|---|
| R-1 | IIS non deve lasciare spento il pool dopo arresti ripetuti (oggi vale il valore predefinito: 5 in 5 minuti) |
| R-2 | Sito già avviato dopo un riavvio del server, prima del primo utente |
| R-3 | Nuovo tentativo dopo un'interruzione breve di SQL Server, senza ripetere una scrittura già riuscita |
| R-4 | Controllo periodico che riavvia il sito bloccato e lascia traccia nel Registro eventi |
| R-5 | Prove di guasto: processo ucciso, SQL spento e riacceso, avvio prima di SQL, disco pieno, riavvio vero della macchina |

**Prima della 1.0:** ripetere la prova di sicurezza e l'analisi del codice su tutto. Le prime due riguardavano le Fasi 1-3.

**Proposte per l'interfaccia.** Per decisione del committente (23/12/2026) si fanno dopo le richieste dell'ufficio. Consigliate: UX-1, UX-3, UX-4, UX-6.

| # | Proposta |
|---|---|
| UX-1 | Riassegnazione in blocco con un passo di conferma ("143 strumenti da A a B"), senza proporre la persona attuale |
| UX-2 | Registro modifiche leggibile: nomi italiani e solo i campi cambiati |
| UX-3 | "Registra e passa al prossimo" per chi registra molte tarature |
| UX-4 | Paginazione con prima, ultima e numero di pagina, anche sopra la tabella |
| UX-5 | Finestre strette: meno colonne, così stato e responsabile restano visibili |
| UX-6 | Nuovo strumento: mostrare subito l'intervallo predefinito del tipo scelto |
| UX-7 | Conservare il PDF scelto dopo un errore del server |
