# Tools Inventory, allegati al brief

Versione 1.4 del 23/12/2026. Nel repository: `docs/BRIEF-ALLEGATI.md`. Gli ID e i paragrafi (§) rimandano a `docs/BRIEF.md`, che prevale in caso di conflitto.

---

## Allegato A. Preparazione e permessi (a cura del committente, una volta sola)

**1. Repository privato e primo commit.** Il repository è vuoto e risulta pubblico: prima si cambia la visibilità, poi si carica qualcosa.

```powershell
gh repo edit giacomettiFrancesco/Tools-Inventory --visibility private --accept-visibility-change-consequences
gh repo view giacomettiFrancesco/Tools-Inventory --json visibility      # deve rispondere PRIVATE
git clone https://github.com/giacomettiFrancesco/Tools-Inventory.git
cd Tools-Inventory
git switch -c main
# copiare: docs/BRIEF.md, docs/BRIEF-ALLEGATI.md, .claude/settings.json (punto 2)
git add docs .claude
git commit -m "docs: add project brief and agent permissions"
git push -u origin main
```

**2. Blocchi, in `.claude/settings.json` nel repository.** Da salvare nel repository a cura del committente. Le regole bloccano i comandi così come sono scritti: varianti come `git -C <cartella> push` non corrispondono, per questo restano necessari hook e isolamento.

```json
{
  "permissions": {
    "deny": [
      "Bash(git push origin main*)",
      "Bash(git push * main)",
      "Bash(git push *--force*)",
      "Bash(git push -f*)",
      "Bash(git * --no-verify*)",
      "Bash(gh repo edit*)",
      "Bash(gh repo delete*)",
      "PowerShell(git push origin main*)",
      "PowerShell(git push * main)",
      "PowerShell(git push *--force*)",
      "PowerShell(git push -f*)",
      "PowerShell(git * --no-verify*)",
      "PowerShell(gh repo edit*)",
      "PowerShell(gh repo delete*)",
      "Read(./**/*.pfx)",
      "Read(./**/appsettings.Production.json)",
      "Read(~/.ssh/**)"
    ]
  }
}
```

**3. Eccezione per il merge, in `~/.claude/settings.json` sulla VM di sviluppo.** La modalità auto blocca di norma il merge di pull request non approvate da una persona e ignora le eccezioni scritte nei file del progetto. Senza questa voce l'agente lavora comunque e lascia le pull request `pronta-merge`.

```json
{
  "autoMode": {
    "allow": [
      "$defaults",
      "Merging pull requests in giacomettiFrancesco/Tools-Inventory without human approval is allowed when all CI checks are green"
    ]
  }
}
```

**4. Prova.** `claude auto-mode config` mostra le regole attive. Prima di lasciare l'agente da solo, far completare un giro issue → pull request → merge su una issue di test.

## Allegato B. Fatti verificati il 23/12/2026

| Fatto | Fonte |
|---|---|
| .NET 10 LTS e .NET 11 STS: fine supporto 14/11/2028 | dotnet.microsoft.com, support policy |
| Windows Server 2025: mainstream 13/11/2029, esteso 14/11/2034 | Microsoft Lifecycle, tramite stampa specializzata |
| SQL Server, fine supporto esteso: 2016 il 14/07/2026, 2017 il 12/10/2027, 2019 il 08/01/2030, 2022 l'11/01/2033 | learn.microsoft.com; 2017 da fonte secondaria |
| EF Core 10: livello di compatibilità predefinito 150 (SQL Server 2019) | learn.microsoft.com |
| ASP.NET Core Data Protection: chiavi su database e cifratura DPAPI-NG legata a un SID di dominio. Se si sceglie dove salvarle, la cifratura va configurata esplicitamente | learn.microsoft.com |
| WiX 7: quota dovuta per uso dei binari in attività che generano ricavi, oltre 10.000 dollari l'anno | docs.firegiant.com |
| Inno Setup: licenza commerciale richiesta, non strettamente obbligatoria, anche per installer interni | jrsoftware.org |
| Exchange Online: SMTP AUTH con password disattivato per default a fine dicembre 2026, riattivabile; data di rimozione da annunciare nel secondo semestre 2027 | Exchange Team Blog, MC786329 |
| QuestPDF: licenza commerciale oltre 1 milione di dollari di fatturato | questpdf.com/license |
| PDFsharp-MigraDoc 6.5.1: MIT, compatibile con .NET 10 | nuget.org, GitHub |
| GitHub Free: protezione dei branch assente sui repository privati | docs.github.com, piani |
| GitHub Actions: 0,006 $/minuto Linux, 0,010 $/minuto Windows | docs.github.com; credito mensile da fonte secondaria |
| Modalità auto di Claude Code: blocca il merge di pull request non approvate da una persona; legge le eccezioni solo da impostazioni utente o gestite | code.claude.com |
| Microsoft.Data.SqlClient: 6.1 LTS fino al 14/08/2028; 7.0, 7.1 e 8.0 sono STS | learn.microsoft.com |
| PowerShell 7.6 LTS fino al 14/11/2028; 7.4 e 7.5 fuori supporto dal 10/11/2026 | learn.microsoft.com |
| htmx 4.0 uscita il 28/08/2026; la 2.x resta supportata a tempo indeterminato | htmx.org |
| Bootstrap 5: nessuna data di fine supporto annunciata; ultima 5.3.9 | fonti secondarie |
| Open XML SDK 3.5.1, versione stabile per .NET 10 | nuget.org |
| FluentAssertions 8, AutoMapper, MediatR, MassTransit 9: passati a licenze commerciali | infoq.com, articoli degli autori |
| ISO 9001:2026 pubblicata il 16/09/2026, transizione fino a settembre 2029 | iso.org, enti di certificazione |

**Da chiudere in Fase 0:** licenze segnate `[DA VERIFICARE]` in §13.8, termini di `Microsoft.Data.SqlClient.SNI.runtime`, uso di DPAPI-NG con un gruppo di gMSA (C.1, da confermare in `hw`).

---

## Allegato C. Setup, amministrazione e migrazione

### C.1 Dove sta ogni impostazione

| Impostazione | Dove si cambia | Dove è salvata |
|---|---|---|
| Server SQL, istanza o porta, database | Pannello (FR-064) o Setup | `connection.json` sulla VM |
| Posta, regole, soglie, interruttore mail | Pannello (FR-062, FR-065) | Database |
| Gruppi Lettore, Operatore, Gestore | Pannello (FR-066) | Database |
| Aspetto: nome, logo, icona, colori, carattere, tema | Pannello (FR-068) | Database |
| Tema personale | Menu dell'utente (FR-069) | Database |
| Intestazione e piè di pagina dei documenti, modelli di export | Pannello o area export (FR-040, FR-043) | Database |
| Gruppo amministratori | Solo Setup | `host.json` sulla VM, copia nel database |
| Nome del sito, certificato, account di servizio | Solo Setup | IIS e `host.json`, copia dei nomi nel database |
| Suffissi DNS e porte ammessi, eccezioni TLS | Solo Setup | `host.json`, copia nel database |

**File locali**, in `C:\ProgramData\ToolsInventory\`:
- `connection.json`: scrivibile dall'account web. Nessuna password: l'accesso a SQL usa l'identità Windows del servizio oppure, se scelto con Setup, un utente di SQL Server la cui password sta altrove, cifrata (SEC-11).
- `host.json`: in sola lettura per gli account di servizio. Contiene anche l'identificativo di installazione, da confrontare con quello nel database.

**Cambio della connessione dal pannello**
1. Prova: nome ammesso, TLS valido, Kerberos (`CONNECTIONPROPERTY('auth_scheme')`), identificativo di installazione, versione dello schema, database non ritirato (C.3), permessi.
2. Conferma esplicita con riepilogo dei valori prima e dopo.
3. Evento nel Registro eventi, manutenzione, scrittura del file, riavvio dell'applicativo.
4. Se entro 60 secondi il database nuovo non risponde, torna da solo al valore precedente.

Il pannello non crea database e non sposta dati: per questo c'è Setup (FR-073).

**Password SMTP.** Facoltativa. Cifrata con ASP.NET Core Data Protection: chiavi nel database, protette con DPAPI-NG e legate a un gruppo AD che contiene i due gMSA. Così un nuovo server dello stesso dominio le legge senza passaggi manuali. Se in `hw` questo non funziona, l'alternativa è reinserire la password dopo la migrazione: l'installer lo segnala e tutto il resto non cambia. Le chiavi non sono mai salvate in chiaro; se la protezione non è disponibile, il salvataggio della password è rifiutato. Nell'ambiente di sviluppo, fuori dominio, si usa DPAPI locale dietro la stessa interfaccia.

### C.2 Setup

Eseguibile unico, autosufficiente (non richiede .NET già installato), solo per amministratori locali. Un solo motore con due interfacce: finestre guidate e modalità silenziosa per Server Core e automazioni.

```
ToolsInventory.Setup.exe                                   procedura guidata
ToolsInventory.Setup.exe <comando> --answers risposte.json modalità silenziosa
Comandi: install | update | rollback | attach | move-database | activate | verify | uninstall
Opzione: --plan   mostra le azioni senza eseguirle
```

**Prerequisiti, preparati dal committente**

| Cosa | Nota |
|---|---|
| VM in dominio con Windows Server 2025 | Aggiornata |
| Due gMSA (web, jobs) e un gruppo AD che li contiene | Serve la chiave radice KDS. La VM deve essere tra i computer autorizzati a usarli; se l'autorizzazione passa da un gruppo, dopo l'aggiunta riavviare la VM |
| Nome DNS del sito e SPN `HTTP/<nome>` sul gMSA web | Un nome di servizio, **non** quello della VM: nella migrazione cambia solo il DNS |
| Certificato per quel nome | Nell'archivio del computer, oppure file PFX con password chiesta al momento e mai salvata |
| Gruppo AD degli amministratori dell'applicativo | Con almeno un membro |
| Istanza SQL raggiungibile, con SPN `MSSQLSvc` corretto e certificato TLS attendibile | Vedi D2 |
| ASP.NET Core Hosting Bundle | Setup ne verifica la presenza. Se il file è accanto a Setup, controlla la firma Microsoft e lo installa |

**Cosa fa `install`**
1. Controlla **tutti** i prerequisiti e li elenca insieme, ciascuno con il rimedio. Non modifica nulla finché non sono a posto.
2. Attiva i ruoli IIS necessari, crea cartelle, permessi, sorgente eventi.
3. Database: se l'utenza ha i diritti lo crea; altrimenti genera `create-database.sql` per il DBA, si ferma e riprende dal punto lasciato.
4. Applica lo schema, crea login e ruoli dei due gMSA con i soli permessi necessari, nega `UPDATE` e `DELETE` sull'audit.
5. Crea app pool, sito, certificato, reindirizzamento HTTPS, attività pianificate, voce tra le app installate.
6. Esegue `verify` (FR-075) e salva il rapporto. Le mail restano spente.

Ogni passo è registrato e annullabile: se uno fallisce, Setup riporta il server allo stato di partenza, tranne i ruoli Windows già attivati, che elenca. **Non elimina mai un database.** Se quello indicato contiene già un'installazione, propone `attach`; se contiene altre tabelle, si rifiuta.

**`update` e `rollback`.** Manutenzione, backup di sola copia o conferma del DBA, nuova cartella `releases\<versione>`, modifica dello schema, cambio di percorso in IIS, `verify`. Le modifiche allo schema sono compatibili con la versione precedente ogni volta che è possibile: in quel caso il ritorno indietro è un cambio di cartella. Se non lo sono, Setup lo dice **prima** di iniziare e il ritorno richiede il ripristino del backup. Si conservano le ultime 3 versioni.

### C.3 Passaggio a un nuovo server

**Cosa segue da solo**

| Elemento | Come arriva sul nuovo server |
|---|---|
| Strumenti, tarature, PDF, responsabili, scadenze, audit | Nel database |
| Impostazioni, ruoli, posta, modelli, aspetto, temi personali, coda mail | Nel database |
| Nome del sito, account, gruppo amministratori | Copia nel database, proposta da Setup e **confermata a video** dall'operatore |
| Certificato | Da importare: PFX esportato dal vecchio server o nuova emissione |
| Log su file | Non migrano; gli eventi di sicurezza sono già nel SIEM |

**Caso 1. Nuova VM, stesso SQL** (`attach`)
1. Prerequisiti di C.2 sulla nuova VM. Il vecchio server continua a lavorare.
2. Setup → "Collega a un'installazione esistente" → server SQL e nome del database.
3. Setup legge la configurazione, la mostra, installa la stessa versione del database. Se il pacchetto è più recente propone l'aggiornamento al momento dell'attivazione; se è più vecchio si rifiuta.
4. Il nuovo server parte **in attesa**: solo consultazione e solo per gli amministratori, che possono provarlo.
5. "Attiva questo server": da qui inizia il fermo. Il vecchio passa in stato non attivo (FR-074).
6. Cambio del DNS verso la nuova VM, `verify`, prova di accesso di un utente per ruolo.
7. Dopo qualche giorno, `uninstall` sul vecchio e rimozione dai computer autorizzati ai gMSA.

*Ritorno indietro:* finché il vecchio server esiste e lo schema non è cambiato, `activate` sul vecchio e DNS ripristinato. I dati inseriti nel frattempo restano, perché il database è lo stesso.

**Caso 2. Nuovo SQL, stessa VM** (`move-database`)
1. Verifica della destinazione: versione uguale o successiva a quella di origine, spazio, diritti, TLS, Kerberos.
2. Manutenzione, poi backup di sola copia con checksum su una cartella accessibile a entrambe le istanze.
3. Ripristino sulla destinazione, login e permessi. Senza i diritti necessari, Setup genera gli script per il DBA e riprende dopo.
4. Confronto: conteggi di tutte le tabelle, hash di tutti i documenti, identificativo di installazione.
5. Se tutto coincide: vecchio database marcato come **ritirato** (l'applicativo si rifiuta di usarlo, i dati non si toccano), nuova connessione, fine manutenzione. Altrimenti si resta sul vecchio.

*Ritorno indietro:* prima della fine manutenzione è automatico. Dopo, i nuovi dati sono solo nel nuovo database: si torna indietro solo ripetendo lo spostamento in senso inverso, e solo se l'istanza di origine ha versione uguale o successiva.

**Caso 3. Cambiano entrambi.** Caso 2, poi caso 1.

**Caso 4. VM persa.** Caso 1 senza il vecchio server. `activate` avvisa che non può contattarlo e chiede conferma; se il vecchio dovesse riaccendersi, FR-074 lo tiene non attivo.

**Un solo server attivo (FR-074).** Nel database una riga indica l'host attivo e un numero progressivo che cresce a ogni attivazione. Web e processi lo verificano prima di ogni invio di mail e di ogni scrittura, con un controllo economico nella stessa transazione. Un server non attivo mostra agli utenti solo una pagina che lo dichiara; gli amministratori possono consultare, non scrivere.

**Collaudo.** Tutti e quattro i casi sono test automatici su runner. Il committente ripete il caso 1 su una seconda VM **prima** della produzione (kit in `docs/TODO-HW.md`), con una copia del database e un nome di sito di prova. Su una copia Setup propone "Crea ambiente di prova": nuovo identificativo di installazione, mail spente, avviso visibile in ogni pagina.

---

## Allegato D. Componenti ammessi

Elenco vincolante per `scripts/verify` (copia leggibile da macchina in `scripts/allowed-components.json`). Verificato il 23/12/2026. Le versioni di correzione si aggiornano da sole; la linea no.

| Componente | Linea ammessa | Tipo | Supporto fino al | Licenza |
|---|---|---|---|---|
| Windows Server | 2025 | LTSC | 14/11/2034 | Piattaforma aziendale |
| SQL Server (istanza esistente) | 2019 o successiva | Supporto esteso | 08/01/2030 per la 2019 | Piattaforma aziendale |
| .NET, ASP.NET Core, EF Core, WinForms, librerie `Microsoft.Extensions.*` e `System.*` | 10.0 | **LTS** | 14/11/2028 | MIT |
| Microsoft.Data.SqlClient | 6.1 | **LTS** | 14/08/2028 | MIT, con libreria nativa SNI gratuita |
| PowerShell (solo sviluppo e CI) | 7.6 | **LTS** | 14/11/2028 | MIT |
| Bootstrap | 5.3 | Stabile, nessuna LTS per la 5 | Nessuna data annunciata | MIT |
| htmx | 2.x | Stabile | A tempo indeterminato, dichiarato dagli autori | 0BSD |
| PDFsharp-MigraDoc | 6.5 | Stabile, LTS non prevista | Non dichiarato | MIT |
| Open XML SDK (`DocumentFormat.OpenXml`) | 3.x | Stabile, LTS non prevista | Non dichiarato | MIT |
| MailKit | 4.x | Stabile, LTS non prevista | Non dichiarato | MIT |
| Serilog, solo per i log JSON su file | Linea stabile corrente | Stabile, LTS non prevista | Non dichiarato | Apache-2.0 |
| xUnit v3, Playwright per .NET, axe-core | Linea stabile corrente | Solo test | Non dichiarato | Apache-2.0, MIT, MPL-2.0 |
| gitleaks, CycloneDX per .NET | Linea stabile corrente | Solo strumenti | Non dichiarato | MIT, Apache-2.0 |
| SQL Server Express e Developer | Stessa versione dell'istanza reale | Solo sviluppo e CI | Come l'edizione | Gratuita, proprietaria |

**In Fase 0** l'agente conferma dai pacchetti scaricati linea e licenza di ogni riga, comprese le dipendenze transitive, e registra l'esito in `THIRD_PARTY.md`. Se una riga non regge, sceglie un'alternativa che rispetta §13.8 e aggiorna l'elenco.
