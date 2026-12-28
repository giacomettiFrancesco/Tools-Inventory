# Tools Inventory

Registro degli strumenti aziendali e delle tarature. ASP.NET Core Razor Pages su .NET 10 LTS, SQL Server, IIS.

## Ripresa di sessione

Leggere nell'ordine: `docs/PROGRESS.md`, `docs/BACKLOG.md`, `docs/DECISIONI.md`, `docs/DOMANDE.md`, poi le sezioni di `docs/BRIEF.md` e `docs/BRIEF-ALLEGATI.md` citate dal primo task aperto. Il progetto tecnico è in `docs/PROGETTAZIONE.md`. Le decisioni registrate non si riaprono.

## Comandi

| Scopo | Comando |
|---|---|
| Tutti i controlli della CI | `pwsh scripts/verify.ps1` |
| Prova che ogni controllo sa fallire | `pwsh scripts/verify.ps1 -SelfTest` |
| Sito in locale con accesso simulato | `pwsh scripts/dev.ps1 -User gestore` |
| Pacchetto di rilascio, e sua prova completa su questa macchina | `pwsh scripts/package.ps1`, poi `pwsh scripts/test-release.ps1` |
| Rilascio, dopo il merge e il sì del committente | tag `vX.Y.Z` sul commit di `main`: `release.yml` prepara la bozza (DEC-154) |
| Misure | `pwsh scripts/bench.ps1` |
| Nuova migrazione dopo una modifica al modello | `pwsh scripts/migration.ps1 -Name Nome` |

La prova su IIS richiede una shell elevata. SQL: variabile `TI_TEST_SQL`, altrimenti `.\TIDEV1`.

## Regole che contano di più

- Limiti invalicabili: §13.6 del brief. Il repository è **pubblico** (DEC-019): push solo lì, mai su `main`, mai `--force` o `--no-verify`.
- Prima di toccare Active Directory o altri sistemi aziendali, anche in sola lettura: fermarsi e chiedere (DEC-014).
- Nel repository nessun dato, nome, host o logo reale. Solo dati sintetici.
- Pacchetti: solo linee e licenze di `scripts/allowed-components.json`. Verificare la licenza **sul pacchetto**, non a memoria: PDFsharp l'ha cambiata (DEC-015).
- Chi usa il driver SQL imposta `UsesSqlClient` nel progetto (DEC-013).
- Mai indebolire un test o un controllo per farlo passare.

## Convenzioni

- In inglese: codice, commenti, commit (Conventional Commits), branch, PR. In italiano: `docs/`, interfaccia, mail.
- Dipendenze tra livelli: `Web`, `Jobs`, `Setup` → `Infrastructure` → `Application` → `Domain`. `DevAuth` → `Web`, mai il contrario.
- Stato e scadenza: solo `StatusRule`, composta con `ParameterSwap`. Mai riscrivere la regola in SQL.
- Scritture: solo tramite `IUnitOfWork` (permesso, server attivo, audit). Ogni caso d'uso inizia con `caller.Demand(...)`.
- Documenti: solo tramite `IDocumentStore`, dentro `IUnitOfWork`.
- Una tabella nuova richiede i suoi permessi in `permissions.sql`.
- Ruoli: claim `AppClaims.Role`, mai `User.IsInRole`, che confronta anche i nomi dei gruppi Windows.
- Ogni test dichiara i requisiti che copre: `[Trait("Req", "FR-020")]`.
