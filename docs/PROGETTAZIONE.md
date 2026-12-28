# Tools Inventory, progetto tecnico

Versione 0.1 del 23/12/2026, basata sul brief 1.4. Dice **come** si realizza ciò che il brief chiede. In caso di conflitto prevale il brief. Le interpretazioni e gli scostamenti sono in [DECISIONI.md](DECISIONI.md) (DEC-nnn), le domande aperte in [DOMANDE.md](DOMANDE.md), i primi task in [BACKLOG.md](BACKLOG.md).

`[DA VERIFICARE]` = ipotesi non ancora provata, con l'indicazione di dove si chiude.

---

## 1. Struttura della soluzione

```
Web ───┐
Jobs ──┼──▶ Infrastructure ──▶ Application ──▶ Domain
Setup ─┘
DevAuth ──▶ Web                (host di sviluppo, mai nel pacchetto: DEC-016)
```

| Progetto | Contiene | Non può contenere |
|---|---|---|
| `Domain` | Entità, regola di stato e scadenza, regole di taratura, calcolo delle soglie | Riferimenti a EF, web, AD |
| `Application` | Casi d'uso, permessi, porte (`IDirectory`, `IMailSender`, `IDocumentStore`, `IClock`…) | SQL, HTTP |
| `Infrastructure` | EF Core, documenti in streaming, LDAP, MailKit, XLSX, PDF, tema | Regole di business |
| `Web` | Razor Pages, middleware | Query dirette al `DbContext` |
| `Jobs` | `run`, `import-trial`, `import`, `watch` | Regole proprie: chiama `Application` |
| `Setup` | Motore a passi, finestre, modalità silenziosa | Regole di dominio |

Un test di architettura verifica le frecce. Un caso d'uso è una classe con un metodo, chiamata direttamente: nessun mediatore.

**Percorso di ogni operazione:** pagina → caso d'uso → controllo del permesso → validazione → transazione (guardia §4, scrittura, audit, eventuale mail in coda) → commit.

---

## 2. Modello dati

Tre schemi SQL: `app` (dati), `audit` (sola aggiunta), `ops` (installazione, coda, processi). Istanti in UTC (`datetime2(0)`), date di dominio in `date`. Chiavi `int` assegnate prima del salvataggio (sequenze HiLo), così l'audit conosce l'ID nella stessa scrittura.

### 2.1 Strumenti e responsabili

| Tabella | Colonne principali | Vincoli |
|---|---|---|
| `app.Instrument` | `Code`, `Description`, `TypeId`, `Manufacturer`, `Model`, `Serial`, `Range`, `Resolution`, `DepartmentId`, `LocationId`, `SubjectToCalibration`, `IntervalMonths`, `FirstDueDate`, `Condition`, `ConditionSince`, `ConditionNote`, `Notes`, `LegacyId`, `RowVersion` | `Code` univoco, collation senza distinzione maiuscole; `IntervalMonths` 1–120 e obbligatorio se soggetto (vincolo `CHECK`); `LegacyId` univoco se presente |
| `app.InstrumentConditionChange` | `InstrumentId`, `From`, `To`, `Since`, `Reason`, `ChangedBy`, `ChangedAt` | `Reason` obbligatorio; sola aggiunta |
| `app.InstrumentType` | `Name`, `DefaultIntervalMonths`, `IsActive` | Nome univoco |
| `app.Department`, `app.Location` | `Name`, `IsActive` | Nome univoco. Si disattivano, non si eliminano |
| `app.Person` | `ObjectGuid`, `Sid`, `DisplayName`, `Mail`, `Department`, `AccountState` | `ObjectGuid` e `Sid` univoci (DEC-003) |
| `app.Assignment` | `InstrumentId`, `PersonId`, `PersonNameSnapshot`, `StartedAt`, `EndedAt`, `AssignedBy` | Indice univoco su `InstrumentId` dove `EndedAt` è nullo: **un solo responsabile attivo, garantito dal database** |

Nella riassegnazione, `EndedAt` del periodo chiuso e `StartedAt` del nuovo sono lo stesso istante: niente buchi né sovrapposizioni (FR-011). FR-012 usa un'unica transazione.

### 2.2 Tarature

| Tabella | Colonne principali | Vincoli |
|---|---|---|
| `app.Calibration` | `InstrumentId`, `Number`, `Date`, `InTolerance`, `Suitable`, `OperatorSid`, `OperatorName`, `Notes`, `Origin`, `LegacyId`, `RequestId`, `CreatedAt` | Esito, decisione e numero nulli solo se `Origin` = importato; `Number` univoco e mai riusato; note obbligatorie se in contrasto; `RequestId` univoco contro il doppio invio |
| `app.CalibrationVoid` | `CalibrationId`, `Reason`, `VoidedBy`, `VoidedAt` | Una sola riga per taratura |
| `app.CalibrationNumber` | `Number`, `PersonSid`, `InstrumentId`, `ReservedUntil` | Numero riservato a chi ha il modulo aperto (DEC-087). Sparisce quando la taratura lo usa |
| `app.CalibrationDocument` | `CalibrationId`, `Number`, `FileName`, `ContentType`, `Size`, `Sha256`, `Content varbinary(max)` | Una riga per documento, da 1 in poi; mai lo stesso contenuto due volte nella stessa taratura (DEC-074) |

L'annullo è una **riga in più**, non una modifica. Così agli account applicativi si nega `UPDATE` e `DELETE` su tutte e tre le tabelle: "una taratura salvata non si modifica" vale anche se il codice ha un difetto.

Indice portante: `Calibration (InstrumentId, Date DESC, CreatedAt DESC, Id DESC) INCLUDE (Suitable, InTolerance)`.

### 2.3 Sistema

| Tabella | Scopo |
|---|---|
| `ops.Installation` | Una riga: `InstallationId`, `IsTestCopy`, `ActiveHost`, `ActivationEpoch`, `MaintenanceOn`, `MaintenanceMessage`, `RetiredAt`, copia di `host.json` |
| `ops.SchemaVersion` | Versione dello schema e versione minima dell'applicativo compatibile |
| `ops.JobRun` | Inizio, fine, esito e contatori di ogni esecuzione |
| `ops.OutboxMail` | `DedupKey` univoca, un destinatario, oggetto, contenuto in JSON (DEC-043), `State`, tentativi, `NextAttemptAt`, `LastError`, chiave del messaggio |
| `ops.ReminderSent` | Univoca su (`InstrumentId`, `DueDate`, `ThresholdDays`); segna i promemoria trattenuti (DEC-040) |
| `ops.DataProtectionKey` | Chiavi per la sola password SMTP |
| `app.Setting` | Una riga per sezione (regole, posta, documenti), JSON con tipo e validazione nel codice, `RowVersion`, autore. La password di posta è cifrata in una colonna a parte, fuori dall'audit |
| `app.RoleMapping` | Ruolo → SID e nome del gruppo AD |
| `app.Appearance`, `app.AppearanceAsset` | Versioni pubblicate (ultime 10), bozze per autore, immagini |
| `app.ExportTemplate` | Definizione JSON, proprietario, condiviso sì/no. Nome unico tra i propri e tra i condivisi |
| `audit.Entry` | Istante, SID e nome dell'autore, operazione, entità, ID, valori prima e dopo (JSON), identificativo di richiesta |

### 2.4 Permessi sul database

| | gMSA web | gMSA jobs |
|---|---|---|
| `app` | `SELECT`, `INSERT`, `UPDATE`; `DELETE` solo su bozze di aspetto, versioni oltre la decima, modelli, associazioni ruoli, numeri riservati | `SELECT`; `UPDATE` su `Person`; `INSERT` sulle tabelle dell'import |
| `app.Calibration*` | `SELECT`, `INSERT`. **`DENY UPDATE, DELETE`** | Come web |
| `audit.Entry` | `SELECT`, `INSERT`. **`DENY UPDATE, DELETE`** | `INSERT`. **`DENY UPDATE, DELETE`** |
| `ops` | `SELECT`, `INSERT`, `UPDATE` | Come web |
| Modifiche allo schema | Mai | Mai |

`ops.Installation` si aggiorna dal web solo per la manutenzione (permesso per colonna). Attivazione e ritiro li scrive Setup.

---

## 3. Regola di stato e scadenza

Una sola espressione C# nel `Domain`, usata in due modi: compilata in memoria (mail, scheda) e tradotta in SQL da EF Core (filtri, contatori, export). Non esistono due versioni da tenere allineate.

```csharp
record CalibrationFacts(Condition, SubjectToCalibration, IntervalMonths, FirstDueDate, LastDate, LastSuitable);
static Expression<Func<CalibrationFacts, DateOnly?>> DueDate;
static Expression<Func<CalibrationFacts, InstrumentStatus>> Status(DateOnly today, int windowDays);
```

**Prova eseguita il 23/12/2026** con EF Core 10.0.16, compatibilità 150, in un prototipo non conservato:

| Verifica | Esito |
|---|---|
| I 9 casi di §5.3, in memoria | Tutti corretti |
| Traduzione in SQL di filtro e proiezione | Riuscita; `AddMonths` diventa `DATEADD(month…)` |
| Ultima taratura letta con `FirstOrDefault()` nella proiezione | **Da evitare**: la sottoquery si ripete circa dieci volte per riga |
| Ultima taratura con `Take(1).DefaultIfEmpty()` in join | **Adottata**: un solo `LEFT JOIN` con `ROW_NUMBER()` |
| Esecuzione su SQL Server e tempi | Provati in Fase 0: 134 ms al 95° percentile, una richiesta alla volta (ADR 0001) |

Lo stato non si salva in tabella: dipende dalla data di oggi. Se in Fase 0 l'elenco non rientra in NFR-01, il ripiego è salvare su `Instrument` data e decisione dell'ultima taratura valida, aggiornate nella stessa transazione.

La scadenza di uno strumento "non idoneo" è vuota, come nella tabella di §5.3. "Oggi" viene da `IClock`, fuso `Europe/Rome`: i test simulano 60 giorni senza attese.

---

## 4. Guardia di scrittura: server attivo e manutenzione

FR-074 è in fase 6, ma il controllo tocca ogni scrittura: nasce in fase 1 (DEC-004).

All'inizio di ogni transazione di scrittura:

```sql
SELECT ActivationEpoch, ActiveHost, MaintenanceOn, RetiredAt
FROM ops.Installation WITH (HOLDLOCK);
```

- Il blocco condiviso resta fino al commit. Per le operazioni del pannello è di aggiornamento (`UPDLOCK`): le altre scritture proseguono, un secondo amministratore attende. Chi attiva un altro server o accende la manutenzione deve attendere le scritture in corso; quelle successive vedono il nuovo valore. Nessuna finestra scoperta.
- Host o progressivo diverso → rifiuto, pagina "server non attivo". Manutenzione → rifiuto, salvo le operazioni del pannello.
- I processi ripetono il controllo prima di **ogni** mail.
- Un intercettore EF rifiuta un salvataggio fuori da una transazione con guardia: una dimenticanza diventa un errore nei test.

**Conseguenza:** in attesa o in manutenzione non si scrive nemmeno l'audit, quindi gli export sono disattivati (FR-061 richiede la voce). Gli accessi negati vanno solo nel Registro eventi.

---

## 5. Autenticazione e autorizzazione

### 5.1 IIS

| Elemento | Impostazione |
|---|---|
| Sito principale | 443 con nome host; autenticazione Windows, anonima disattivata |
| Provider | Solo `Negotiate:Kerberos`; NTLM rimosso |
| Decifratura dei ticket | Con l'identità dell'app pool, perché lo SPN è sul gMSA. Modalità kernel spenta: accesa, nel dominio il sito rifiutava tutti (DEC-144). Con `Negotiate:Kerberos` IIS rifiuta NTLM in tutti e due i modi: lo prova `tests/Directory/iis-provider.ps1` |
| Health check | Percorso `/health` con accesso anonimo, sullo stesso indirizzo del sito (DEC-022). Un middleware risponde 404 a chi non è sul server |
| Porta 80 | Sito separato, solo reindirizzamento |
| App pool | Sempre attivo, una sola istanza, gMSA web |

### 5.2 Identità e ruoli

1. Dal token si leggono SID dell'utente e dei gruppi, compresi quelli annidati.
2. I ruoli si ricavano da `RoleMapping`; Amministratore solo da `host.json`.
3. L'utente si collega a `Person` tramite SID. La riga la crea chi assegna uno strumento, non il primo accesso (DEC-029).
4. Un cambio di gruppo vale dal successivo accesso a Windows dell'utente: è un limite di Kerberos, da scrivere nel manuale.

### 5.3 Matrice ruolo × operazione

È la sorgente del test di FR-060: una tabella nel codice, letta dai casi d'uso e dai test.

| Operazione | Lettore | Operatore | Amministratore |
|---|---|---|---|
| Consultare strumenti, tarature, PDF, scadenziario | ✔ | ✔ | |
| "I miei strumenti", tema personale | ✔ | ✔ | solo tema |
| Esportare, modelli personali | ✔ | ✔ | |
| Registrare e annullare una taratura | | ✔ | |
| Strumenti, condizione, elenchi, assegnazioni | | ✔ | |
| Modelli condivisi | | ✔ | |
| Pannello, audit, processi, coda mail | | | ✔ |

I ruoli si sommano: chi amministra e consulta sta in due gruppi. Il Gestore del brief non c'è più (DEC-146): `RoleMap` conta come Operatore chi sta ancora in quel gruppo.

### 5.4 Protezione delle richieste

- CSP: `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self'; object-src 'none'; frame-ancestors 'none'; form-action 'self'; base-uri 'none'`.
- Antiforgery su ogni scrittura, più controllo di `Origin` / `Sec-Fetch-Site`.
- **Due portachiavi distinti** (DEC-002): quello dell'antiforgery è locale alla VM e rigenerabile, quello della password SMTP sta nel database. Con un portachiavi unico nel database, a SQL fermo la pagina FR-064 non potrebbe inviare il modulo che serve a ripararlo.
- Limiti di frequenza e di concorrenza con i middleware di ASP.NET Core, per utente.

---

## 6. Connessione SQL e avvio

`connection.json` contiene `current`, `previous` e `state` (`confirmed` / `pending`).

1. Il pannello prova la destinazione (controlli di Allegato C.1) e mostra il confronto: identificativo, versione dello schema, progressivo di attivazione, **data dell'ultima voce di audit e conteggi**. Una copia ripristinata vecchia ha lo stesso identificativo: senza questi dati sembrerebbe valida (DEC-005).
2. Alla conferma: evento nel Registro eventi, manutenzione, file scritto in modo atomico con `state = pending`, arresto ordinato. IIS riavvia alla richiesta successiva, che la pagina stessa ripete.
3. All'avvio con `pending`: se il database risponde ed è valido → `confirmed`; dopo 60 secondi senza esito → torna `previous`.
4. `Jobs` con `pending` termina senza fare nulla.

**Utenti di SQL Server**, in alternativa agli account di Windows, per un'istanza fuori dal dominio. Lo decide solo Setup: `host.json` contiene i due nomi (`sqlLogins`), e se mancano si usa Windows, come in ogni installazione precedente.

- Le password stanno in `sql\web.bin` e `sql\jobs.bin`: cifrate con DPAPI per il computer, e leggibili ciascuna da un solo account. Su un'altra macchina non si aprono; su questa la difesa sono i permessi del file.
- Ogni password è associata a un server. Il pannello può solo cambiare database su quello: così né chi lo usa né un `connection.json` alterato possono farla arrivare altrove (SEC-16).
- Gli utenti creati da Setup si chiamano `<siteName>_<computer>_web` e `_jobs`: ogni server ha i suoi. Le loro password non seguono le regole di Windows sui tentativi sbagliati, che permetterebbero a chiunque di bloccare il sito.
- Setup apre connessioni solo da `InstallationDatabase`, verso il server scritto da chi lo esegue o ammesso da `host.json`. Con una password vale solo quello scelto con Setup: `connection.json` lo può scrivere il sito, e chi lo controllasse riceverebbe la password dell'installatore.
- Il controllo dei diritti (`SqlSignIn.ExcessQuery`) elenca ciò che è previsto e segnala tutto il resto. Lo usano Setup, il pannello e la Panoramica.
- A SQL Server arriva l'impronta della password, non la password: le tracce dell'istanza non la contengono. Senza il diritto sugli accessi ogni utente cambia la propria durante l'accesso.
- Durante il cambio le password nuove si conservano prima di impostarle, accanto a quelle in uso. Se qualcosa si interrompe, Setup le prova e tiene quelle che funzionano.
- Il certificato di SQL Server deve essere verificato: con Kerberos chi si mette in mezzo non ottiene nulla di riutilizzabile, con una password sì. Fa eccezione solo `testEnvironment`.
- Una password illeggibile non impedisce l'avvio: il sito parte, SQL Server lo rifiuta e la Panoramica spiega il rimedio.

Connessione: `Integrated Security`, `Encrypt=Mandatory`, `TrustServerCertificate=false`. Per un'istanza con nome si indica **la porta fissa**: SQL Browser userebbe UDP 1434, che §8.3 non apre.

A database fermo restano disponibili solo FR-063 e FR-064, con aspetto iniziale e gruppo amministratori da `host.json`. Ogni componente che servono queste due pagine non deve toccare il database: c'è un test dedicato.

---

## 7. Documenti

**Caricamento:** limite di dimensione → file temporaneo gestito da ASP.NET → controllo di estensione, firma `%PDF-` e file non vuoto → SHA-256 → transazione unica con taratura, documento in streaming, audit ed eventuale mail FR-033.

**Scaricamento:** da SQL a un file temporaneo e da lì al browser, senza caricare il file in memoria e senza tenere occupata la connessione (DEC-038). PDF in linea; altri formati storici solo come allegato. Sempre `nosniff`.

EF Core non trasmette i binari in streaming: `IDocumentStore` usa ADO.NET sulla **stessa** connessione e transazione. Il limite del pannello va da 1 a 25 MB e vale per tutti i certificati di una taratura insieme; 25 resta il tetto fisso.

---

## 8. Processi e mail

`Jobs run`, ogni 15 minuti, prende un blocco applicativo (`sp_getapplock`) e poi:

1. guardia §4 e registrazione in `JobRun`;
2. allineamento persone, una volta al giorno;
3. dalle 7:00, una volta al giorno, promemoria;
4. dal lunedì, una volta per settimana ISO, riepilogo ai gestori (se lunedì è fermo, parte alla ripresa);
5. invio della coda.

**Promemoria.** Soglie in giorni rispetto alla scadenza: −30, −7, 0, poi +7, +14, +21…

```
per ogni strumento "in scadenza" o "scaduto":
    soglia = la più recente già raggiunta oggi
    se (strumento, scadenza, soglia) non è in ReminderSent → inserisci e aggiungi alla mail del destinatario
una mail per indirizzo al giorno, chiave "reminder:{data}:{indirizzo}"
```

Usare solo la soglia più recente risolve da sé il recupero dopo un fermo. Le righe in `ReminderSent` e la mail in coda nascono nella stessa transazione.

**Coda.** `Pending → Sent`, oppure nuovo tentativo con attesa 1, 5, 15, 60 minuti e poi ogni 4 ore fino a 24, quindi `Failed`. Se il processo cade tra l'accettazione del relay e l'aggiornamento della riga, la mail riparte con lo stesso `Message-ID`: è il limite residuo di un invio "almeno una volta".

Invio ed esito stanno nella stessa transazione, che comincia dalla guardia di §4 (DEC-039). Un rifiuto definitivo del server (5xx) porta subito a `Failed`; dalla pagina Invii si può rimettere in coda.

**Parti indipendenti.** Se una parte dell'esecuzione fallisce le altre proseguono, e l'esecuzione risulta fallita.

**Interruttore spento** (DEC-006, DEC-040): i messaggi si registrano come `Suppressed` e non partono mai, nemmeno alla riaccensione. In manutenzione invece la coda aspetta.

---

## 9. Filtri ed export

Un **catalogo dei campi** nel codice, unico per elenco, scadenziario, export e modelli:

```
FieldDefinition(Key, Etichetta, Tipo, Operatori, Espressione, Formato, Larghezza)
```

- Dal browser arrivano solo chiavi. Una chiave o un operatore fuori catalogo → 400.
- I filtri viaggiano nella query string (chiave, operatore, valori), al massimo 8.192 caratteri (`web.config`). Per il filtro **Responsabile** nell'indirizzo si usa l'ID, non il nome. Il testo cercato è quello che si scrive, e dalla 0.27.0 può essere anche il nome di un responsabile (DEC-148).
- `contiene` usa `LIKE` con caratteri speciali neutralizzati. Su 5.000 righe è una scansione: ammessa e misurata (DEC-007).
- La selezione delle righe sta nel `sessionStorage` e si invia solo alla generazione, via POST, come elenco di ID.

| Formato | Come |
|---|---|
| XLSX | `OpenXmlWriter` in streaming su file temporaneo che si cancella alla chiusura, poi risposta. Un errore a metà non produce un file scaricato a metà |
| CSV | UTF-8 con BOM, separatore `;` |
| PDF | Tabelle disegnate con SkiaSharp e carattere OFL incorporato (DEC-015, ADR 0003) |

I valori di testo passano tutti da un'unica funzione di neutralizzazione (SEC-08). In XLSX sono celle di tipo testo; date e numeri sono tipizzati.

---

## 10. Aspetto

- L'Amministratore sceglie tre colori; un generatore in `Domain` calcola le tonalità per i due temi. Se il contrasto è sotto 4,5:1 varia la sola luminosità, a passi, fino al valore richiesto, e mostra scelto e applicato.
- Uscita: `/tema/{versione}.css`, con cache lunga. La stessa struttura alimenta mail (stili in linea) e documenti.
- `data-bs-theme` è scritto dal server secondo la preferenza. Per "come il sistema", un piccolo script esterno in testa alla pagina lo decide prima del disegno, senza lampeggi e senza violare la CSP.
- Bozza per autore, visibile solo a chi la modifica. La pubblicazione crea una versione; il ripristino ne crea una nuova uguale alla vecchia, così la storia resta lineare.

---

## 11. Setup

Un motore a passi, condiviso tra finestre e modalità silenziosa:

```csharp
interface ISetupStep { Check(); Plan(); Apply(); Undo(); }
```

- `Check` di tutti i passi prima di qualsiasi `Apply`. `--plan` si ferma dopo `Plan`.
- Un giornale su disco registra i passi fatti: serve ad annullare e a riprendere dopo l'intervento del DBA.
- Lo schema è uno script SQL idempotente generato dalle migrazioni e incluso nel pacchetto: Setup e DBA eseguono **lo stesso file**.
- Le finestre WPF si caricano solo in modalità guidata, così l'eseguibile funziona su Server Core.
- Su un server già installato lavora `SetupCommands`: controlla, scrive l'intervento nel diario, chiama `ServerMover` per passare da uno stato all'altro, verifica, conclude. Un errore nuovo rispetto alla verifica fatta prima annulla tutto (DEC-062).
- Le risposte del server sono anche in `ops.Installation.ServerSettings`: `attach` le propone al nuovo server.
- Il pacchetto dichiara le migrazioni che il programma si aspetta. Così una versione diversa da quella di Setup si può verificare e si può tornare indietro.
- `import` (FR-050) gira come attività pianificata su richiesta con il gMSA jobs, da una cartella fissa scrivibile solo dagli amministratori: la persona che lo lancia non ha diritti sul database (DEC-008).

---

## 12. Pagine

| Percorso | Contenuto | Fase |
|---|---|---|
| `/` | Contatori, "I miei strumenti" | 1, contatori in 2 |
| `/strumenti`, `/strumenti/{id}`, `/strumenti/nuovo`, `/strumenti/{id}/modifica` | Elenco, scheda, moduli | 1 |
| `/strumenti/{id}/taratura` | Registrazione in una schermata | 2 |
| `/tarature/{id}/annulla` | Annullo con motivo | 2 |
| `/tarature/{id}/documenti/{numero}` | PDF | 2 |
| `/riassegna` | Riassegnazione in blocco | 1 |
| `/elenchi` | Reparti, ubicazioni, tipi | 1 |
| `/scadenziario` | Scadute, in scadenza, per mese | 3 |
| `/export`, `/export/modelli` | Export massivo, modelli | 4 |
| `/export/genera`, `/strumenti/{id}/pdf` | File, solo via POST perché ogni export va in audit | 4 |
| `/admin/…` | Panoramica, connessione, ruoli, aspetto, manutenzione, audit; regole, posta, invii; documenti | 1, 3, 4 |

---

## 13. Dipendenze: esito del primo controllo

Verificato sui pacchetti scaricati, solo per il ramo EF Core + driver SQL. Il resto dell'Allegato D è un task di Fase 0.

| Pacchetto transitivo | Problema | Rimedio |
|---|---|---|
| `Microsoft.Identity.Client.NativeInterop` 0.20.6 | Versione 0.x e licenza proprietaria Microsoft fuori elenco | Escluso insieme a `Microsoft.Identity.Client.Broker`: compila e non finisce nell'output. Serve ad accessi Entra ID, qui non usati. Connessione reale provata in Fase 0 (ADR 0001) |
| `System.Configuration.ConfigurationManager`, `System.Diagnostics.EventLog`, `System.Security.Cryptography.ProtectedData` 9.0.21 | Linea 9.0, STS e fuori supporto dal 10/11/2026 | Fissare la versione 10.0 in `Directory.Packages.props` |
| `Azure.*`, `Microsoft.Identity.*`, `Microsoft.IdentityModel.*` | MIT, ma assenti dall'Allegato D | Da aggiungere all'elenco come transitivi |
| `Microsoft.Data.SqlClient.SNI.runtime` 6.0.3 | Licenza Microsoft, già ammessa da §13.8 | Registrare i termini in `THIRD_PARTY.md` |

---

## 14. Rischi tecnici da chiudere per primi

| Rischio | Dove si chiude |
|---|---|
| Tempi dell'elenco con stato calcolato su 5.000 strumenti e 50.000 tarature | **Chiuso** (ADR 0001). Resta la prova di carico |
| Generazione dei PDF lunghi | **Chiuso** con SkiaSharp (ADR 0003) |
| Driver SQL senza i pacchetti Entra ID | **Chiuso** (ADR 0001) |
| Combinazione IIS + Kerberos + gMSA + Extended Protection | Fase 1 `hw`: da provare **presto**, non a fine fase |
| DPAPI-NG con gruppo di gMSA | Fase 3 `hw`; ripiego già previsto in Allegato C.1 |
