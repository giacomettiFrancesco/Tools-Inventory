# Tools Inventory, manuale operativo

Per il reparto ICT. Versione 0.22 del programma. Tutti i nomi sono inventati: sostituiscili con i tuoi, ma non scriverli nel repository, che è pubblico.

`[DA VERIFICARE]` indica ciò che è stato letto nel codice ma si può confermare solo sull'ambiente reale: dominio, gMSA, relay di posta, istanza SQL.

## 1. Che cosa si installa

| Parte | Dove | Note |
|---|---|---|
| Sito | IIS, sito e pool di applicazioni `ToolsInventory` | Solo HTTPS, accesso Windows |
| Reindirizzamento | IIS, sito `ToolsInventory-http` | Manda dalla porta 80 a HTTPS |
| Processi | Utilità di pianificazione, `\ToolsInventory\run` | Ogni 15 minuti |
| Import dello storico | Utilità di pianificazione, `\ToolsInventory\import-trial` e `\ToolsInventory\import` | Solo a richiesta (§17) |
| Sorveglianza del sito | Utilità di pianificazione, `\ToolsInventory\watch` | Ogni minuto, con l'account di sistema (§8) |
| Programma | `C:\Program Files\ToolsInventory\releases\<versione>` | Sola lettura per gli account di servizio |
| Impostazioni e log | `C:\ProgramData\ToolsInventory` | Vedi sotto |
| Dati | Database su un'istanza SQL Server esistente | Strumenti, tarature, PDF, ruoli, impostazioni, registro modifiche, coda delle mail |

In `C:\ProgramData\ToolsInventory`:

| File o cartella | Contenuto |
|---|---|
| `host.json` | Scelte fatte con Setup. Non modificabile dagli account di servizio |
| `connection\connection.json` | Server e database in uso. Nessuna password |
| `sql` | Solo con gli utenti di SQL Server (§3): le due password, cifrate per questo computer. Ogni account di servizio può leggere solo la sua |
| `keys` | Chiavi per proteggere i moduli del sito. Legate a questo computer, si ricreano da sole |
| `logs` | Log del sito e dei processi |
| `import` | Storico da importare. Ci scrivono solo gli amministratori del server (§17) |
| `import-report` | Rapporti dell'import. Contengono dati aziendali |
| `setup\journal.json` | Diario di Setup: risposte, versione in uso, interventi interrotti. Non modificarlo |
| `setup\verify.txt` | Ultimo rapporto di verifica |

## 2. Che cosa sa fare Setup

Senza argomenti si apre la procedura guidata, che chiede che cosa vuoi fare. Gli stessi comandi si possono dare da una finestra aperta come amministratore:

| Comando | Quando | Vedi |
|---|---|---|
| `install` | Prima installazione | §4 |
| `verify` | Per controllare tutto, quando vuoi | §5 |
| `configure` | Nuovo certificato, altri gruppi o porte; riparazione | §10 |
| `update`, `rollback` | Nuova versione; ritorno alla precedente | §14, §15 |
| `attach`, `activate` | Nuovo server, o server perso | §16 |
| `move-database` | Nuova istanza SQL Server | §11 |
| `sql-passwords` | Password nuove per gli utenti di SQL Server | §10 |
| `uninstall` | Rimozione dal server. Il database resta | §13 |

- `--plan` mostra che cosa farebbe, senza modificare nulla. Vale con tutti, tranne `verify` e `uninstall`.
- Su un server già installato il file di risposte può contenere **solo ciò che cambia**, o mancare: il resto viene dal diario. Se la cartella delle impostazioni non è quella iniziale, indicala con `dataDirectory`.
- Ogni intervento viene scritto nel diario prima di cominciare. Se fallisce, Setup rimette tutto com'era. Se si interrompe, per esempio per un riavvio, esegui `rollback`: finché non lo fai gli altri comandi si fermano.
- Un comando alla volta: se un altro è ancora al lavoro sulla stessa installazione, Setup lo dice e non fa nulla. Aspetta che finisca.
- Attivazioni, aggiornamenti, modifiche e spostamenti finiscono nel Registro eventi, evento 4010.

## 3. Prerequisiti

### Server

- Windows Server 2025, aggiornato e in dominio. Il brief indica 2 processori virtuali, 8 GB di RAM e un disco dati da 40 GB.
- Un utente amministratore del server per eseguire Setup. Non un amministratore del dominio: vedi [SICUREZZA-DOMINIO.md](SICUREZZA-DOMINIO.md).
- ASP.NET Core 10 Hosting Bundle, il componente di Microsoft che fa funzionare il sito su IIS. Se manca lo installa Setup, dopo IIS, in uno di questi modi:
  - **Il server raggiunge internet:** Setup lo scarica da `builds.dotnet.microsoft.com`, ma solo se glielo permetti. La procedura guidata te lo chiede; da riga di comando aggiungi `--download` a `install` o `attach`. Prende l'ultima versione 10.0 e ne controlla impronta e firma. Lo fa prima di ogni altra cosa: se lo scaricamento non riesce, il server resta com'era.
  - **Il server non raggiunge internet:** scarica il file dal sito di Microsoft da un altro computer e mettilo accanto a Setup. Il nome deve essere del tipo `dotnet-hosting-10.*-win.exe`. Se il file c'è, Setup usa quello e non scarica nulla.
- Le funzionalità di IIS le attiva Setup.

### Active Directory

- Due gMSA diversi: uno per il sito, uno per i processi. Il server deve essere autorizzato a usarli. Setup controlla solo che esistano. Prova prima con `Test-ADServiceAccount` `[DA VERIFICARE]`.
- Per il gMSA dei processi, il diritto di accedere come processo batch `[DA VERIFICARE]`.
- Lo SPN `HTTP/strumenti.example.invalid` registrato sul gMSA del sito `[DA VERIFICARE]`.
- Un gruppo per gli amministratori dell'applicativo, con almeno un membro.
- Due gruppi di sicurezza, per Lettore e Operatore. Si associano dal pannello, dopo l'installazione. Le liste di distribuzione non funzionano.
- Solo se il server di posta chiede una password: un gruppo che contiene i due gMSA. Dopo averlo creato può servire il riavvio del server `[DA VERIFICARE]`.

Per cosa l'applicativo chiede al dominio, cosa può e non può farvi, e le impostazioni di sicurezza consigliate (account, gruppi, delega, firewall, eventi da sorvegliare), vedi [SICUREZZA-DOMINIO.md](SICUREZZA-DOMINIO.md).

### Nome, certificato e rete

- Un nome DNS per il sito, non quello del server. Un indirizzo IP non va bene, perché Kerberos usa il nome.
- Un certificato per quel nome, con chiave privata, nell'archivio **Personale** del computer. Va bene anche un wildcard: `*.example.invalid` vale per `strumenti.example.invalid`, non per `strumenti.sede.example.invalid` né per il nome breve `strumenti`. In alternativa un file PFX da importare con la procedura guidata. **Conserva il PFX**: importata così, la chiave non si può più esportare dal server.
- Sui PC, il sito nella zona Intranet locale, con un criterio di gruppo `[DA VERIFICARE]`.

| Direzione | Porte | Scopo |
|---|---|---|
| Dai PC al server | 443 e 80 | Sito e reindirizzamento |
| Dal server ai domain controller | Porte standard di dominio | Accesso e ricerche |
| Dal server a SQL Server | 1433, o la porta fissa dell'istanza | Database |
| Dal server al server di posta | 25, 465 o 587 | Mail |

### SQL Server

- Versione 2019 o successiva, TCP/IP attivo. Per un'istanza con nome usa la porta fissa: `sql01.example.invalid,14330`.
- Certificato TLS attendibile per il server applicativo.
- SPN `MSSQLSvc` corretto: l'accesso deve avvenire con Kerberos `[DA VERIFICARE]`. Non serve con gli utenti di SQL Server.
- Permessi: vedi sotto.

#### Account di Windows o utenti di SQL Server

| | Account di Windows | Utenti di SQL Server |
|---|---|---|
| **Quando** | SQL Server è nel dominio. È la scelta iniziale | SQL Server è fuori dal dominio, o in un altro |
| **Password** | Nessuna | Una per il sito e una per i processi, più quella di chi installa, se anche lui non ha un account di Windows sull'istanza |
| **Certificato di SQL Server non verificato** | Ammesso, sconsigliato | **Rifiutato**: chi si mette in mezzo leggerebbe la password |

Se puoi, scegli gli account di Windows: non c'è nulla da custodire.

Con gli utenti di SQL Server prepara:

1. L'istanza in **autenticazione mista**: in Management Studio, proprietà del server, **Sicurezza**. Poi va riavviata.
2. Un certificato di SQL Server di cui il server applicativo si fidi. Se non c'è una CA comune, chi gestisce SQL Server ne crea uno e lo assegna all'istanza:

   ```powershell
   $c = New-SelfSignedCertificate -DnsName sql01.example.invalid -CertStoreLocation Cert:\LocalMachine\My -KeySpec KeyExchange -NotAfter (Get-Date).AddYears(3)
   Export-Certificate -Cert $c -FilePath .\sql01.cer
   ```

   L'account del servizio di SQL Server deve poter leggere la chiave privata. Si assegna con **Gestione configurazione SQL Server**, protocolli dell'istanza, **Certificato**, poi si riavvia. Sul server applicativo, dopo aver confrontato l'impronta con chi l'ha creato:

   ```powershell
   Import-Certificate -FilePath .\sql01.cer -CertStoreLocation Cert:\LocalMachine\Root
   ```

   In `sqlServer` scrivi lo stesso nome del certificato. Alla scadenza va rinnovato allo stesso modo `[DA VERIFICARE]`.
3. Un utente per chi installa, con i permessi della tabella più sotto. Bastano `CREATE ANY DATABASE` e `ALTER ANY LOGIN`.

Gli utenti del sito e dei processi **li crea Setup**, con password casuali che nessuno deve conoscere. Se invece li vuole creare chi gestisce SQL Server, vedi §4.

#### Chi crea il database

Lo crea Setup: database, tabelle, accessi, ruoli e permessi. Non devi preparare nulla a mano. Nessuno ha bisogno di `sysadmin`.

Il database può essere creato in due modi. Il risultato è identico, perché il testo eseguito è lo stesso:

- **Lo fa Setup**, se chi lo esegue ha i diritti della tabella qui sotto.
- **Lo fa chi gestisce SQL Server**, con lo script `create-database.sql` che Setup prepara quando i diritti mancano (§4).

#### Permessi di chi esegue Setup

| Operazione | Permessi necessari su SQL Server | Se mancano |
|---|---|---|
| Installazione, database nuovo | `CREATE ANY DATABASE` e `ALTER ANY LOGIN` sull'istanza | Script `create-database.sql` |
| Installazione, database già creato e vuoto | `ALTER ANY LOGIN` sull'istanza e `db_owner` sul database | Script `create-database.sql` |
| Aggiornamento che non cambia lo schema | Ruolo `ti_setup` nel database, con `--backup-done` | Lo assegna chi gestisce SQL Server |
| Aggiornamento che cambia lo schema | `db_owner` sul database | Script `update-database.sql` |
| Copia prima dell'aggiornamento, e suo ripristino | Essere **proprietario** del database e avere `CREATE ANY DATABASE` sull'istanza; oppure `db_owner` e il ruolo del server `dbcreator` | Copia fatta da altri, poi `--backup-done` |
| Spostamento del database | Sulla vecchia istanza, come per la copia. Sulla nuova, `CREATE ANY DATABASE` e `ALTER ANY LOGIN` | Script `move-1-origine.sql` e `move-2-destinazione.sql` |
| Collegare un server con gli stessi gMSA, attivarlo, configurarlo, tornare alla versione precedente | Ruolo `ti_setup` nel database | Lo assegna chi gestisce SQL Server |
| Collegare un server con gMSA diversi, o a una copia di prova | `db_owner` sul database; `CREATE ANY DATABASE` e `ALTER ANY LOGIN` sull'istanza | Script `attach-database.sql` |

Chi crea il database ne diventa proprietario, quindi ha già `db_owner`. Chi viene solo aggiunto a `db_owner` non è proprietario: SQL Server gli lascia fare una copia ma **non ripristinarla**, perciò Setup gli chiede `--backup-done`. Gli script aggiungono da soli chi esegue Setup al ruolo `ti_setup`.

Per dare i permessi dell'installazione, chi gestisce SQL Server esegue:

```sql
USE master;
IF SUSER_ID(N'AZIENDA\installatore') IS NULL CREATE LOGIN [AZIENDA\installatore] FROM WINDOWS;
GRANT CREATE ANY DATABASE TO [AZIENDA\installatore];
GRANT ALTER ANY LOGIN TO [AZIENDA\installatore];
```

Per un utente di SQL Server la seconda riga è `CREATE LOGIN [installatore] WITH PASSWORD = N'...';`, e il nome non ha dominio.

Sono permessi ampi, soprattutto `ALTER ANY LOGIN`. Finita l'installazione toglili:

```sql
USE master;
REVOKE CREATE ANY DATABASE FROM [AZIENDA\installatore];
REVOKE ALTER ANY LOGIN FROM [AZIENDA\installatore];
```

Senza `CREATE ANY DATABASE`, all'aggiornamento Setup non fa la copia da solo: falla fare e usa `--backup-done`, oppure ridai il permesso per il tempo necessario.

Chi esegue Setup e resta proprietario del database può leggere e cambiare tutti i dati. Se non va bene, fai eseguire lo script a chi gestisce SQL Server: Setup lavora con il solo ruolo `ti_setup`.

#### Permessi degli account di servizio

Li assegna Setup, o lo script. **Non aggiungere questi account ad altri ruoli**, nemmeno `db_datareader` o `db_owner`: `verify` controlla i ruoli.

| Account | Ruolo nel database | Che cosa può fare | Che cosa gli è vietato |
|---|---|---|---|
| gMSA del sito | `ti_web` | Leggere e scrivere i dati, accodare mail, attivare la manutenzione | Cambiare o eliminare tarature, documenti, annullamenti e registro delle modifiche. Cambiare lo schema. Attivare un server |
| gMSA dei processi | `ti_jobs` | Leggere i dati, allineare le persone, inviare mail, importare lo storico | Come sopra. Non cambia gli strumenti già presenti e non legge il registro delle modifiche |
| Chi esegue Setup senza altri diritti | `ti_setup` | Controllare l'installazione, attivare un server, attivare la manutenzione | Cambiare i dati e lo schema |

Con gli utenti di SQL Server valgono gli stessi ruoli e gli stessi divieti. Setup e il pannello **rifiutano** un utente che ha qualcosa in più del suo ruolo, anche solo `db_datareader`, e dicono che cosa: potrebbe cambiare tarature e registro delle modifiche. La **Panoramica** lo segnala se i diritti vengono aggiunti dopo.

Sull'istanza i due account hanno solo l'accesso: nessun ruolo del server. Per vedere chi ha i ruoli:

```sql
USE ToolsInventory;
SELECT r.name AS Ruolo, u.name AS Account
FROM sys.database_role_members m
JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
JOIN sys.database_principals u ON u.principal_id = m.member_principal_id
ORDER BY r.name;
```

## 4. Installazione

### Controllare il pacchetto

Il pacchetto contiene `ToolsInventory.Setup.exe`, `answers.example.json`, `THIRD-PARTY-NOTICES.txt` con le licenze dei componenti, `sbom.json` e `SHA256SUMS`. Confronta l'impronta con quella nel file `SHA256SUMS`:

```powershell
Get-FileHash .\ToolsInventory.Setup.exe -Algorithm SHA256
```

Dalla 0.27.0 i file sono compilati da GitHub e hanno un'attestazione: dice da quale versione dei sorgenti vengono. Si controlla da un PC con Internet e [GitHub CLI](https://cli.github.com), con il comando scritto nelle note di ogni versione. Se il controllo fallisce, non usare il file.

### Procedura guidata

1. Avvia `ToolsInventory.Setup.exe` come amministratore.
2. Scegli **Nuova installazione** e premi **Avanti**. A sinistra vedi sempre a che punto sei.
3. Compila **Sito**, **Account** e **Database**. Un valore sbagliato viene segnalato sotto il suo campo.
   - **Importa...** carica un certificato da file PFX: la password serve solo in quel momento.
   - **Prova connessione** dice subito se SQL Server risponde e se il database c'è. Non modifica nulla.
   - Per gli utenti di SQL Server premi **Cambia...**, accanto ad **Accesso a SQL Server**.
   - Le cartelle e le eccezioni alla sicurezza sono in **Opzioni avanzate**.
4. **Riepilogo** elenca che cosa farà Setup, oppure i problemi, ciascuno con il rimedio. Finora non è stato modificato nulla. Dopo averli risolti premi **Riprova**; con **Indietro** correggi i valori.
5. Premi **Installa**. In **Esito** segui i passi uno per uno e poi leggi la verifica finale (§5) e che cosa fare dopo.

Se qualcosa non va, la causa è in alto, in rosso. **Mostra dettagli** apre il testo completo, da copiare per chi ti aiuta. **Torna all'inizio** mostra che cosa si può fare adesso su quel server.

La procedura guidata chiede solo i valori principali. Per gli altri (porte, suffissi DNS, nome del sito in IIS) installa da riga di comando, con un file di risposte.

### Installazione silenziosa

Prepara il file di risposte, per esempio `C:\Install\answers.json`:

```json
{
  "siteHost": "strumenti.example.invalid",
  "certificateThumbprint": "0000000000000000000000000000000000000000",
  "webAccount": "EXAMPLE\\gmsa-ti-web$",
  "jobsAccount": "EXAMPLE\\gmsa-ti-jobs$",
  "administratorsGroup": "EXAMPLE\\TI-Amministratori",
  "sqlServer": "sql01.example.invalid,1433",
  "database": "ToolsInventory",
  "installDirectory": "C:\\Program Files\\ToolsInventory",
  "dataDirectory": "C:\\ProgramData\\ToolsInventory",
  "secretsGroup": "EXAMPLE\\TI-Servizi",
  "allowedDnsSuffixes": ["example.invalid", "posta.example.invalid"]
}
```

Nel file non va mai una password. Un campo sconosciuto viene rifiutato. I primi sei campi sono obbligatori. Gli altri:

| Campo | Se manca | A cosa serve |
|---|---|---|
| `database` | `ToolsInventory` | Lettere, cifre e trattini bassi, iniziando con una lettera |
| `installDirectory`, `dataDirectory` | Come nell'esempio | Cartelle nuove o vuote, una fuori dall'altra |
| `siteName` | `ToolsInventory` | Nome di sito, pool, attività e origine degli eventi |
| `httpsPort`, `httpPort` | 443 e 80 | Porte del sito |
| `bindAddress` | `*` | Lascia `*`, salvo che il server abbia più indirizzi e il sito debba usarne uno solo |
| `secretsGroup` | Nessuno | Gruppo dei due gMSA. Senza, nessuna password di posta si può salvare |
| `allowedDnsSuffixes` | Quelli di `siteHost` e `sqlServer` | Domini ammessi per SQL Server e posta. Se lo scrivi **sostituisce** i valori iniziali: riportali tutti |
| `allowedSqlPorts` | 1433 | Porte ammesse quando si cambia database dal pannello |
| `allowedMailPorts` | 25, 465, 587 | Porte ammesse per la posta |
| `allowUntrustedSqlCertificate` | `false` | Accetta un certificato SQL non verificato. Sconsigliato, resta segnalato |
| `allowUnencryptedMail` | `false` | Ammette un server di posta senza cifratura. Sconsigliato, resta segnalato |
| `backupDirectory` | Cartella predefinita dell'istanza | Dove SQL Server scrive la copia prima di un aggiornamento o di uno spostamento, come la vede SQL Server |
| `useSqlLogins` | `false` | Sito e processi entrano con utenti di SQL Server. Non si cambia dopo: rimuovi e ricollega (§13, §16) |
| `sqlSetupLogin` | Il tuo account di Windows | L'utente di SQL Server di chi esegue Setup |
| `sqlWebLogin`, `sqlJobsLogin` | Li crea Setup | I due utenti, se li ha già creati chi gestisce SQL Server. Solo con `useSqlLogins` |
| `testEnvironment` | `false` | Solo per prove con account locali. Mai in produzione |

Da una finestra aperta come amministratore:

```powershell
.\ToolsInventory.Setup.exe install --answers C:\Install\answers.json --plan
.\ToolsInventory.Setup.exe install --answers C:\Install\answers.json
```

Il primo comando controlla e mostra il piano, senza modificare il server. Il secondo installa e verifica.

| Codice di uscita | Significato |
|---|---|
| 0 | Fatto |
| 1 | Non fatto: controlli non superati, errore o verifica fallita (`verify`) |
| 2 | Comando o file di risposte sbagliato |
| 3 | Fatto, ma la verifica finale segnala errori |

Se un passo fallisce, Setup rimuove quelli già fatti. Restano le funzionalità di Windows, Hosting Bundle e il database.

### Con gli utenti di SQL Server

Al file di risposte aggiungi:

```json
  "useSqlLogins": true,
  "sqlSetupLogin": "installatore"
```

Setup chiede le password dopo il comando, senza mostrarle mentre le scrivi. Se lo lancia un programma, le legge da tre variabili d'ambiente e poi le toglie:

| Variabile | Di chi | Quando |
|---|---|---|
| `TI_SQL_SETUP_PASSWORD` | `sqlSetupLogin` | Con ogni comando, tranne `uninstall` |
| `TI_SQL_WEB_PASSWORD`, `TI_SQL_JOBS_PASSWORD` | `sqlWebLogin` e `sqlJobsLogin` | Solo se gli utenti li ha creati chi gestisce SQL Server |

Non scriverle in un comando, che resta nella cronologia, né in un file. Così la variabile si imposta senza mostrare la password; alla fine va tolta anche dalla finestra:

```powershell
$env:TI_SQL_SETUP_PASSWORD = [Net.NetworkCredential]::new('', (Read-Host 'Password' -AsSecureString)).Password
```

```powershell
Remove-Item Env:TI_SQL_SETUP_PASSWORD
```

Setup non registra le password da nessuna parte. Conserva solo quelle del sito e dei processi, cifrate, nella cartella `sql`.

**Se gli utenti li crea chi gestisce SQL Server:** all'inizio di `create-database.sql` scrive due password, diverse e di almeno 12 caratteri, poi lo esegue e te le dà. Senza password lo script si ferma prima di creare qualcosa. Tu aggiungi `sqlWebLogin` e `sqlJobsLogin`, con i nomi che Setup ti ha indicato, e riavvii Setup.

### Se non hai i diritti su SQL Server

1. Setup si ferma nei controlli e scrive `create-database.sql`: accanto al file di risposte, oppure sul desktop se usi la procedura guidata.
2. Chi gestisce SQL Server lo legge e lo esegue. Crea database, tabelle, accessi e permessi. Si può ripetere e non cancella dati.
3. Riavvia Setup **dallo stesso server**, con lo stesso utente e le stesse risposte. Riconosce il database e prosegue.

## 5. Verifica finale

Parte da sola dopo l'installazione. Per ripeterla, come amministratore e con un utente che può leggere il database:

```powershell
.\ToolsInventory.Setup.exe verify
```

Il rapporto resta in `C:\ProgramData\ToolsInventory\setup\verify.txt`. Prima di eseguirla:

- termina la manutenzione, altrimenti il controllo dei processi fallisce;
- ricorda che avvia davvero l'attività pianificata: se le mail sono accese, quelle in coda possono partire.

| Controllo | Se è in errore |
|---|---|
| File del programma integri | Scopri chi ha modificato i file. Poi `configure` con il pacchetto della stessa versione (§10) |
| Programma e impostazioni non modificabili dagli account di servizio | Togli i diritti di scrittura agli account indicati. Il proprietario deve essere il gruppo Administrators |
| Certificato del sito | Importalo con la chiave privata, oppure rinnovalo (§10). L'attenzione parte 30 giorni prima |
| Sito in HTTPS, accesso anonimo rifiutato | In IIS: sito e pool avviati, accesso anonimo spento, accesso Windows acceso. Poi leggi i log |
| HTTP reindirizzato a HTTPS | Controlla il sito `ToolsInventory-http` in IIS |
| Accesso Windows solo con Kerberos | Nei provider lascia solo `Negotiate:Kerberos`. Protezione estesa su **Obbligatoria**. Autenticazione in modalità kernel spenta. Rimette tutto a posto `configure` senza file di risposte |
| Gruppo degli amministratori | Confronta `host.json` con le risposte. Se il testo parla di versione precedente, riavvia il pool |
| Il sito raggiunge il database | Leggi il log. Cause frequenti: accesso del gMSA, SPN o certificato di SQL Server, firewall |
| Database, schema e ruoli degli account | Il dettaglio dice che cosa manca. Se hai `create-database.sql`, chi gestisce SQL può rieseguirlo. Se il server attivo è un altro, vedi §16 |
| Connessione cifrata a SQL Server | L'attenzione segnala l'eccezione scelta con Setup. Installa su SQL un certificato attendibile |
| Accesso a SQL Server con Kerberos | Registra lo SPN `MSSQLSvc` dell'istanza |
| Accesso a SQL Server con utente e password | Prende il posto del precedente. Il dettaglio dice se la password è sbagliata, scaduta o illeggibile, o se l'utente ha troppi diritti. Di solito basta `sql-passwords` (§10) |
| L'attività pianificata lavora sul database | Controlla che sia attiva, l'ultimo risultato e il diritto di accesso come processo batch del gMSA |
| Eventi di sicurezza nel Registro eventi | Manca l'origine `ToolsInventory`. La ricrea `configure` |
| Il sito raggiunge il server di posta | Passa anche se la posta non è configurata. Altrimenti guarda **Panoramica** e **Invii** |
| Il sito riparte da solo | Dice che cosa manca. Esegui `configure` senza file di risposte: rimette pool, sorveglianza e ripristino del servizio web come devono essere |

La verifica lavora dal server stesso. Prova sempre anche dal PC di un utente: solo da lì si controllano DNS, SPN del sito e fiducia nel certificato `[DA VERIFICARE]`.

## 6. Prima configurazione

Accedi da un PC con un utente del gruppo degli amministratori e apri **Amministrazione**. Segui questo ordine:

1. **Panoramica**: tutto deve essere **OK**, tranne posta e mail. In alto, **Da completare** elenca ciò che manca, con il collegamento alla pagina.
2. **Ruoli**: associa i due gruppi.
3. **Aspetto**: nome, logo e colori. Facoltativo.
4. **Posta**: server e mail di prova.
5. **Regole**: indirizzi per riepilogo e avvisi, e soglie. Lascia spento **Invia le mail**.
6. Un Operatore compila **Tipi, reparti, ubicazioni**, poi inserisce strumenti e responsabili.
7. Quando i dati sono completi, in **Regole** spunta **Invia le mail** e premi **Salva**.

Accendere le mail all'ultimo evita promemoria su dati parziali. I promemoria non partono subito: arrivano dalle 7:00 successive, con la situazione del giorno. Il primo riepilogo arriva il lunedì dopo.

### Ruoli

1. Accanto al ruolo premi **Cambia**.
2. Scrivi almeno 3 caratteri del nome del gruppo e premi **Cerca**. Compaiono al massimo 20 gruppi.
3. Premi **Assegna**.

- Ogni ruolo ha un solo gruppo. I gruppi annidati funzionano `[DA VERIFICARE]`.
- I ruoli si sommano. L'Amministratore non può consultare gli strumenti senza un altro ruolo.
- **Togli** lascia il ruolo a nessuno, subito e senza chiedere conferma.
- Chi cambia gruppo deve uscire da Windows e rientrare.
- Fino alla versione 0.25 c'era anche il ruolo **Gestore**. Se aveva un gruppo, la pagina lo mostra ancora: quelle persone hanno i permessi dell'Operatore. Aggiungile al gruppo degli Operatori, poi premi **Togli**.
- Gli amministratori si riconoscono dal gruppo scritto in `host.json`. Entrano anche con il database fermo.

### Server di posta

La scelta consigliata è un relay interno senza password.

1. In **Posta** compila **Server**, **Porta**, **Cifratura** e **Indirizzo del mittente**, poi premi **Salva**. Solo se il server lo richiede, spunta **Il server di posta chiede utente e password**.
2. In **Mail di prova** scrivi il tuo indirizzo e premi **Invia la prova**. Parte anche a mail spente, ma non in manutenzione.
3. Controlla che il messaggio arrivi `[DA VERIFICARE]`.

- **STARTTLS (porte 25 e 587)** oppure **TLS dall'inizio (porta 465)**. Il certificato del server di posta deve essere attendibile per il server applicativo. Se è di un'autorità aziendale, il suo certificato radice deve essere già su questo computer; il server di posta deve presentare anche gli intermedi. La lista dei certificati revocati non serve.
- Il nome del server deve finire con un suffisso ammesso con Setup.
- Con un nome utente servono la password, una connessione cifrata e `secretsGroup` `[DA VERIFICARE]`. La password salvata non si può rileggere. Se cambi server, porta o utente devi riscriverla.

### Regole

| Campo | Valore iniziale | Limiti |
|---|---|---|
| **Invia le mail** | Spento | Richiede il server di posta e almeno un indirizzo |
| **Indirizzi per riepilogo e avvisi** | Nessuno | Uno per riga, al massimo 20. Non dipendono dai gruppi |
| **Giorni di "In scadenza"** | 30 | Da 1 a 365 |
| **Promemoria prima della scadenza, in giorni** | 30, 7, 0 | Da 1 a 10 valori, nessuno oltre i giorni di "In scadenza" |
| **Dopo la scadenza, un promemoria ogni quanti giorni** | 7 | Da 1 a 90 |
| **Dimensione massima dei certificati di una taratura, in MB** | 25 | Da 1 a 25, tutti insieme |

## 7. Lavoro dei processi

L'attività `\ToolsInventory\run` parte ogni 15 minuti e fa, nell'ordine:

1. una volta al giorno, allinea con Active Directory nome, mail, reparto e stato dei responsabili;
2. una volta al giorno, dalle 7:00, prepara i promemoria;
3. una volta alla settimana, dal lunedì alle 7:00, prepara il riepilogo per gli indirizzi scritti in **Regole**;
4. invia le mail in coda, al massimo 500 per volta.

Se una parte fallisce, le altre proseguono. Se il server era fermo, il lavoro riprende alla prima esecuzione.

Una mail non accettata si ritenta dopo 1, 5, 15 e 60 minuti, poi ogni 4 ore. Dopo 24 ore, o subito se il rifiuto è definitivo, diventa **Non inviata**. Poiché i processi girano ogni 15 minuti, le attese brevi si allungano fino all'esecuzione successiva. In rari casi, dopo un'interruzione, una mail può arrivare due volte.

## 8. Controllo quotidiano

### Panoramica

In alto dice se tutto funziona. Per ogni componente con un problema spiega che cosa fare e, se si risolve dal pannello, porta alla pagina giusta.

Controlla i componenti ogni volta che la apri.

| Componente | Attenzione | Errore |
|---|---|---|
| **Database** | Edizione Express oltre il 70% del limite (7 GB, o 35 dalla versione 2025) | Non risponde, oppure il suo schema non va bene per questa versione: di solito è stata ripristinata una copia fatta prima di un aggiornamento |
| **Server attivo** | Manutenzione attiva | Questo server non può scrivere |
| **Processi pianificati** | Nessuna esecuzione riuscita da 35 minuti, oppure manutenzione attiva | Da 2 ore |
| **Active Directory** | | Non risponde |
| **Server di posta** | Non configurato | Non risponde o rifiuta |
| **Coda delle mail** | Mail non inviate, mail spente, oppure manutenzione attiva | Mail in attesa da più di 2 ore |
| **Certificato del sito** | Scade entro 30 giorni | Scaduto o assente |
| **File di log** | | Il sito non riesce a scriverli: disco pieno, o permessi cambiati |
| **Eccezioni di sicurezza** | Una o più attive | |

Tre attenzioni possono essere una vostra scelta: **Eccezioni di sicurezza**, **Server di posta** non configurato e mail spente. Con **Accetta** la riga diventa verde e dice chi l'ha accettata e quando. Se la situazione cambia, per esempio con un'eccezione in più, l'attenzione torna. **Segnala di nuovo** la rimette subito. Le altre attenzioni e gli errori non si possono accettare. Accettare un'eccezione non la rende sicura: la verifica di Setup la segnala sempre.

### Indirizzi per il monitoraggio

Rispondono solo a richieste che partono dal server stesso. Dagli altri computer la risposta è 404. L'agente di monitoraggio va quindi eseguito sul server:

```powershell
curl.exe --resolve strumenti.example.invalid:443:127.0.0.1 https://strumenti.example.invalid/health/ready
```

| Indirizzo | Che cosa controlla |
|---|---|
| `/health/live` | Il sito risponde |
| `/health/ready` | Il database risponde, appartiene a questa installazione e ha uno schema che questa versione può usare. `Unhealthy` se è più vecchio del programma, `Degraded` se lo ha cambiato una versione più recente |
| `/health/mail` | Il server di posta risponde e nessuna mail aspetta da più di 2 ore. Va bene anche se la posta non è configurata |
| `/health/jobs` | L'attività pianificata ha completato un'esecuzione nelle ultime 2 ore |
| `/health/space` | Con SQL Server Express, i dati sono sotto il 70% del limite: 10 GB, o 50 dalla versione 2025. Raggiunto il limite nessuno può più salvare. Con le altre edizioni va sempre bene |
| `/health/settings` | Il sito usa l'`host.json` attuale |
| `/health/sql-signin` | `Healthy` con l'accesso scelto in Setup, Kerberos o utente di SQL Server, `Degraded` con un altro |

La risposta è `Healthy` (200), `Degraded` (200) o `Unhealthy` (503). Per `/health/sql-signin` e `/health/ready` guarda il testo, non solo il codice.

I processi fermi li segnala `/health/jobs`. Per i dettagli guarda il risultato dell'attività pianificata:

```powershell
Get-ScheduledTaskInfo -TaskPath '\ToolsInventory\' -TaskName run
```

`LastTaskResult` vale 0 se è andata bene o non c'era nulla da fare, 1 se una parte è fallita, 2 se il comando è sbagliato. Se non risponde Active Directory o il server di posta resta 0: per questi guarda la **Panoramica**. Per sapere quale parte, chi gestisce SQL può leggere:

```sql
SELECT TOP (20) Command, StartedAt, EndedAt, Succeeded FROM ops.JobRun ORDER BY Id DESC;
```

Gli orari sono in UTC. `run` è l'esecuzione intera, `sync-people` l'allineamento, `reminders` i promemoria. Il motivo di un errore è nei file `jobs-*.log` (vedi Log).

### Che cosa riparte da solo

| Che cosa succede | Che cosa fa il programma |
|---|---|
| Il server si riavvia | Il sito parte con Windows, prima del primo utente. L'attività pianificata recupera l'esecuzione saltata |
| Il processo del sito si arresta | Riparte subito, anche se succede molte volte di seguito |
| Il sito è attivo ma non risponde | L'attività `watch` lo prova ogni minuto. Dopo tre tentativi a vuoto termina il processo, se è partito da almeno due minuti, Windows ne avvia uno nuovo e resta l'evento 4011 |
| All'avvio l'account del sito non riesce ad accedere, per esempio perché il server parte prima dei domain controller | Windows spegne il pool e lo lascia spento. L'attività `watch` lo riaccende, di solito entro un minuto, e riprova finché ci riesce. Ogni volta resta l'evento 4012 |
| Il servizio web di Windows si arresta | Windows lo riavvia, con le impostazioni di ripristino che Setup aggiunge se mancano |
| SQL Server si ferma | Le pagine dicono subito "Servizio non disponibile", il pannello resta aperto. Entro qualche secondo dal ritorno di SQL Server riprende tutto, senza riavvii |
| Il database è in sola lettura, per esempio durante un ripristino | Si consulta tutto. Chi salva legge "Modifiche sospese" |
| SQL Server si interrompe per pochi secondi | Chi consulta di solito non se ne accorge. Un salvataggio interrotto non lascia dati a metà |
| Active Directory o la posta non rispondono | Il resto funziona. Le mail aspettano in coda |

Ogni notte alle 4:00 IIS sostituisce il processo del sito; il nuovo risponde prima che il vecchio si chiuda.

**Un evento 4011 va sempre capito**, anche se il sito ha ripreso: guarda i log di quell'ora. Per fermare apposta il sito ferma il pool o il sito in IIS: la sorveglianza lo lascia fermo. Se dopo l'evento il sito non riprende, la causa non è il processo: controlla certificato, binding e servizio `W3SVC`. Se vuoi solo impedire le modifiche usa la manutenzione (§12).

La stessa attività elimina i log di IIS di questo sito dopo 30 giorni: IIS non lo fa mai, e col tempo riempirebbero il disco.

Restano fuori i guasti che fermano l'intero server o SQL Server: per quelli valgono le copie (§9) e il passaggio a un altro server (§16).

### Registro eventi

Registro **Applicazione**, origine `ToolsInventory`. I testi sono in inglese.

| Evento | Significato |
|---|---|
| 4001 | Accesso negato: utente, operazione e pagina |
| 4002 | Impostazione cambiata dal pannello: manutenzione, ruoli, database, aspetto, regole, posta. Anche le mail di prova |
| 4003 | Taratura annullata |

```powershell
Get-WinEvent -FilterHashtable @{ LogName='Application'; ProviderName='ToolsInventory'; Id=4001,4002,4003 } -MaxEvents 50
```

- Il 4002 si scrive **prima** del salvataggio: prova un tentativo, non sempre un cambio riuscito. L'esito è in **Registro modifiche**.
- Inoltra questi eventi al SIEM. Molti 4001 dello stesso utente meritano un controllo.
- Dopo l'installazione controlla che il testo degli eventi si legga `[DA VERIFICARE]`.

### Log

In `C:\ProgramData\ToolsInventory\logs`, un file al giorno, `web-AAAAMMGG.log`, una riga JSON per evento. Restano 30 giorni, al massimo 100 file da 100 MB. L'attività pianificata scrive nella stessa cartella `jobs-AAAAMMGG.log`, una riga di testo per ogni parte dell'esecuzione, con il motivo di ciò che non riesce.

L'utente che vede un errore può darti un **Codice di riferimento**. Cercalo nei log:

```powershell
Select-String -Path C:\ProgramData\ToolsInventory\logs\web-*.log -SimpleMatch '<codice>'
```

Lo stesso codice compare negli eventi (`Reference`) e in **Registro modifiche** (**Riferimento**).

## 9. Copia e ripristino

### Che cosa copiare

| Che cosa | Quando | Perché |
|---|---|---|
| Database | Almeno ogni giorno | Contiene tutto: dati, PDF, impostazioni |
| Certificato in formato PFX | A ogni rinnovo, in un luogo protetto | Non sempre si può esportare dal server |
| Pacchetto di Setup della versione in uso | A ogni aggiornamento | Serve per ricostruire il server |

Il server applicativo non va copiato: si ricostruisce con Setup dal database (§16). Prima di un aggiornamento Setup fa una sua copia del database; quella giornaliera resta a chi gestisce SQL Server.

### Ripristinare il database

`[DA VERIFICARE]` con una prova prima dell'uso vero, poi ogni anno.

1. Disattiva l'attività `\ToolsInventory\run` e ferma il pool `ToolsInventory`. Se la copia è più vecchia dell'ultimo cambio di server (§16), fermali **anche sul server precedente**: per quella copia è ancora lui quello attivo.
2. Chi gestisce SQL ripristina la copia con lo stesso nome e sulla stessa istanza.
3. Avvia il pool. Se `verify` dice che lo schema è più vecchio del programma, esegui `update`; se dice che il server non è quello attivo, esegui `activate`.
4. Entra nel pannello e, in **Regole**, togli **Invia le mail**.
5. Controlla **Panoramica**, alcuni strumenti e l'ultima voce del **Registro modifiche**.
6. Riattiva l'attività e aspetta un'esecuzione. Le mail rimaste in coda nella copia diventano **Trattenute**.
7. Riaccendi le mail.

I passi 4 e 6 evitano di spedire di nuovo le mail rimaste in coda nella copia. Un promemoria inviato dopo la copia può comunque arrivare una seconda volta. Le modifiche fatte dopo la copia sono perse: avvisa gli utenti.

### Provare il ripristino, ogni anno

Si fa con un ambiente di prova separato, senza toccare quello vero:

1. Chi gestisce SQL ripristina una copia recente **con un altro nome**, per esempio `ToolsInventory_Prova`.
2. Su un altro server, con un altro nome di sito e il suo certificato, prepara il file:

   ```json
   { "sqlServer": "sql01.example.invalid,1433", "database": "ToolsInventory_Prova", "siteHost": "strumenti-prova.example.invalid" }
   ```

3. Esegui:

   ```powershell
   .\ToolsInventory.Setup.exe attach --answers C:\Install\prova.json --test-copy
   ```

La copia prende un'identità sua, le mail restano spente e ogni pagina avvisa che è un ambiente di prova. Setup accetta solo un database ripristinato con un altro nome e mai usato: su quello vero si rifiuta. Indica sempre la copia, e controlla due volte il nome.

## 10. Rinnovo del certificato, altre modifiche e riparazione

### Rinnovare il certificato

1. Importa il nuovo certificato, con la chiave privata, nell'archivio **Personale** del computer. La procedura guidata lo può fare al posto tuo.
2. Scrivi in un file la nuova impronta:

   ```json
   { "certificateThumbprint": "0000000000000000000000000000000000000000" }
   ```

3. Esegui:

   ```powershell
   .\ToolsInventory.Setup.exe configure --answers C:\Install\certificato.json
   ```

4. Quando tutto è a posto, elimina il certificato vecchio.

Il sito resta fermo per qualche secondo.

### Altri valori

Allo stesso modo si cambiano `siteHost`, le porte, `bindAddress`, `administratorsGroup`, `secretsGroup`, `allowedDnsSuffixes`, `allowedSqlPorts`, `allowedMailPorts`, `allowUntrustedSqlCertificate`, `allowUnencryptedMail` e `backupDirectory`.

Cartelle, account, `siteName` e il modo di entrare in SQL Server non si possono cambiare: rimuovi l'installazione e ricollegala (§13, §16). I dati restano nel database.

Non modificare `host.json` a mano: il prossimo `configure` lo riscriverebbe.

### Cambiare le password di SQL Server

Solo se l'installazione usa gli utenti di SQL Server:

```powershell
.\ToolsInventory.Setup.exe sql-passwords
```

Setup ferma il sito per qualche secondo, fa due password casuali nuove, le imposta e le conserva. Vale per tutti gli utenti, anche quelli creati da chi gestisce SQL Server, che non deve fare nulla. Se il comando si interrompe, ripetilo.

- Non servono permessi: ogni utente cambia la propria. Con `ALTER ANY LOGIN` Setup può anche sostituire una password persa o sbloccare un utente.
- Se la password poteva essere nota ad altri, chiudi anche le sessioni già aperte: Setup lo fa se chi lo esegue ha `VIEW SERVER STATE` e `ALTER ANY CONNECTION`, altrimenti avvisa che va fatto da chi gestisce SQL Server.

**Se le password le vuole scegliere o cambiare chi gestisce SQL Server, prima ferma il sito.** Altrimenti il sito continua a provare quella vecchia, e in pochi secondi SQL Server blocca l'utente:

```powershell
Disable-ScheduledTask -TaskPath '\ToolsInventory\' -TaskName run
```

```powershell
& "$env:windir\System32\inetsrv\appcmd.exe" stop apppool /apppool.name:ToolsInventory
```

Dopo il cambio metti le password in `TI_SQL_WEB_PASSWORD` e `TI_SQL_JOBS_PASSWORD` (§4) ed esegui `sql-passwords`: le prova, le conserva e riavvia tutto.

Serve anche quando la password salvata non si legge più, per esempio perché la cartella è stata copiata su un altro computer.
### Riparare

`configure` senza file rimette a posto programma, permessi (anche quelli aggiunti a un singolo file), sito, attività pianificate e origine degli eventi. Per riparare i file del programma serve il pacchetto della stessa versione. Il database non è necessario.

## 11. Spostamento del database

### Con Setup

È il modo consigliato: copia, confronta e solo alla fine cambia. Gli utenti non possono lavorare per tutta la durata.

1. Prepara la nuova istanza: versione uguale o successiva, certificato attendibile, SPN (§3).
2. Prepara una cartella che **tutte e due** le istanze possano usare, per esempio una condivisione di rete. Lì passa una copia completa dei dati: proteggila.
3. Scrivi il file:

   ```json
   { "sqlServer": "sql02.example.invalid,1433", "backupDirectory": "\\\\file01.example.invalid\\copie" }
   ```

4. Esegui prima con `--plan`, poi senza:

   ```powershell
   .\ToolsInventory.Setup.exe move-database --answers C:\Install\sposta.json
   ```

Setup confronta tutte le tabelle e l'impronta di ogni documento. Se qualcosa non coincide resta in uso il database di prima. Se coincide, il vecchio viene marcato come ritirato: è intatto, ma l'applicativo si rifiuta di usarlo.

Se il tuo utente non ha i diritti, Setup lascia due script, `move-1-origine.sql` e `move-2-destinazione.sql`. Chi gestisce SQL li esegue nell'ordine, poi rilanci lo stesso comando.

- Il primo chiude il database a ogni scrittura e fa la copia: da lì gli utenti vedono la manutenzione. In testa spiega come riaprirlo se si rinuncia.
- Il secondo crea il database, gli accessi e confronta i dati. Se si ferma sul confronto, elimina quel database e ripeti i due script.
- Il tuo utente deve avere il ruolo `ti_setup` nel database, che i due script gli danno anche nella destinazione.

**Con gli utenti di SQL Server** Setup li crea anche nella nuova istanza, con password diverse. Se usi gli script, chi gestisce SQL ne scrive due nel secondo: mettile in `TI_SQL_WEB_PASSWORD` e `TI_SQL_JOBS_PASSWORD` prima di rilanciare.

Alla fine elimina la copia nella cartella e, quando non serve più, il vecchio database. Per tornare indietro ripeti lo spostamento in senso inverso con un nome nuovo.

### Dal pannello

Con gli utenti di SQL Server da qui si passa solo a un altro database **della stessa istanza**: un altro server riceverebbe la password, e lo può scegliere solo chi amministra il server. Se il database è già stato portato su un'altra istanza, rimuovi l'installazione e ricollegala (§13, §16).

Serve quando chi gestisce SQL ha **già** portato il database altrove con i suoi strumenti `[DA VERIFICARE]`:

1. Attiva la manutenzione, così nessuno scrive durante la copia.
2. Chi gestisce SQL copia il database sulla nuova istanza, con versione uguale o successiva, e crea gli accessi dei due gMSA. Servono anche lo SPN e un certificato attendibile.
3. Il nuovo server deve avere un suffisso DNS e una porta ammessi. All'inizio la sola porta ammessa è la 1433.

Poi, in **Amministrazione**, pagina **Database**:

1. Scrivi server e database e premi **Prova**.
2. Confronta le due colonne: ultima modifica, strumenti e tarature devono coincidere.
3. Premi **Usa il nuovo database e riavvia**.
4. Dopo qualche secondo apri la **Panoramica**.
5. Se avevi attivato la manutenzione, terminala ora: la copia l'ha conservata.
6. Esegui `verify`.

Il sito rifiuta un database di un'altra installazione, con schema diverso, senza Kerberos, senza permessi o con dati più vecchi. Se il nuovo non risponde entro un minuto, torna da solo al precedente. Il vecchio database resta intatto e in manutenzione.

La pagina funziona anche con il database fermo. In quel caso non può confrontare i dati: controlla tu che la copia sia la più recente.

## 12. Manutenzione

1. In **Manutenzione** scrivi, se vuoi, un messaggio per gli utenti.
2. Premi **Attiva la manutenzione**.
3. Alla fine premi **Termina la manutenzione**.

Mentre è attiva gli utenti vedono solo il messaggio, entro 10 secondi. Resta aperto il pannello, all'indirizzo `/admin`. Nessuna mail parte e i processi non lavorano: la **Panoramica** li dà fermi per la manutenzione: è un avviso, non un errore. La pagina degli utenti si riapre da sola. La pagina **Manutenzione** mostra che cosa leggono gli utenti. Le mail in coda partono dopo la fine.

La manutenzione si scrive nel database. Se il database è fermo non si può attivare.

## 13. Rimozione

Per il database il server rimosso resta quello attivo, finché non ne attivi un altro (§16).

Salva i log, se ti servono, poi:

```powershell
.\ToolsInventory.Setup.exe uninstall
```

- Da riga di comando non chiede conferma. La procedura guidata sì.
- Rimuove sito, pool, assegnazione del certificato, attività pianificata, origine degli eventi, programma, impostazioni e log.
- Usa i valori registrati nel diario, qualunque cosa dica il file di risposte. Conta solo `dataDirectory`, che dice dove cercarlo.
- Le cartelle `import` e `import-report` restano, se contengono file: eliminale tu quando non servono più. Non impediscono una nuova installazione.
- Restano anche database, accessi SQL, certificato, funzionalità di Windows, Hosting Bundle, gMSA, gruppi, DNS e SPN.
- La voce tra i programmi installati non offre la rimozione: si fa con Setup.

## 14. Aggiornamento della versione

1. Controlla l'impronta del nuovo pacchetto (§4).
2. Avvisa gli utenti: vedono la manutenzione per qualche minuto.
3. Con il nuovo Setup, prima con `--plan` e poi senza:

   ```powershell
   .\ToolsInventory.Setup.exe update
   ```

Setup mette in manutenzione, copia il database, affianca la nuova versione a quella in uso, aggiorna lo schema, cambia e verifica. Se la verifica trova un errore che prima non c'era, torna da solo alla versione di prima.

- Se il tuo utente non può copiare e ripristinare il database, fatti confermare che esiste una copia del giorno e aggiungi `--backup-done`.
- Se non può modificare lo schema, Setup lascia `update-database.sql` per chi gestisce SQL Server: mette in manutenzione, fa la copia e cambia lo schema. Poi rilancia con `--backup-done`.
- Se una modifica dello schema non è compatibile con la versione in uso, lo dicono sia `--plan` sia lo script. In quel caso, senza i diritti per ripristinare la copia, Setup non può tornare indietro da solo: lo fa chi gestisce SQL Server.
- La copia resta nella cartella delle copie di SQL Server: eliminala quando sei sicuro della nuova versione.
- Restano sul server le ultime tre versioni.
- Se il server si spegne proprio alla fine, gli utenti possono restare in manutenzione: qualunque comando di Setup la termina.

## 15. Ritorno alla versione precedente

```powershell
.\ToolsInventory.Setup.exe rollback
```

- Dopo un intervento **interrotto** riporta versione, impostazioni e, se serve, il database a com'erano.
- Dopo un aggiornamento **riuscito** torna alla versione precedente. I dati inseriti nel frattempo restano.
- Se la versione precedente non può usare il nuovo schema, Setup si rifiuta e lo spiega: servirebbe la copia fatta prima dell'aggiornamento, e i dati inseriti dopo andrebbero persi. Un aggiornamento di questo tipo lo dichiara già in `--plan`.

## 16. Passaggio a un altro server

Un solo server alla volta può scrivere e inviare mail: quello attivo. Il database lo sa e rifiuta gli altri.

### Nuovo server, stesso database

1. Prepara il nuovo server (§3): gli stessi gMSA, autorizzati anche qui, e il certificato con la chiave privata. Usa il pacchetto della versione in uso.
2. Scrivi il file. Il resto viene letto dal database:

   ```json
   { "sqlServer": "sql01.example.invalid,1433", "database": "ToolsInventory" }
   ```

3. Con `--plan` controlla i valori letti, poi esegui:

   ```powershell
   .\ToolsInventory.Setup.exe attach --answers C:\Install\collega.json
   ```

   Il server vecchio continua a lavorare. Quello nuovo è **in attesa**: si apre solo agli amministratori e non scrive. Per consultare gli strumenti serve, come sempre, anche il ruolo Lettore.

4. Provalo dal server stesso o da un PC che risolve il nome verso il nuovo indirizzo.
5. Quando sei pronto:

   ```powershell
   .\ToolsInventory.Setup.exe activate
   ```

   Il vecchio smette subito di scrivere; entro un minuto le sue pagine dicono che non è quello attivo.

6. Cambia il DNS. Finché i PC ricordano il vecchio indirizzo vedono la pagina del server non attivo: abbassa la durata del record il giorno prima.
7. Prova un accesso per ruolo. Dopo qualche giorno rimuovi il vecchio con `uninstall` e togli il suo computer da quelli autorizzati ai gMSA.

**Tornare indietro:** `activate` sul vecchio server e DNS di prima. I dati restano, perché il database è lo stesso. Se nel frattempo lo schema è cambiato in modo non compatibile con la sua versione, il vecchio server si rifiuta: va prima aggiornato.

Se l'attivazione si interrompe, esegui `rollback` sul nuovo server: la annulla se non era ancora avvenuta, altrimenti la completa.

**Con gli utenti di SQL Server** nel file scrivi anche `sqlSetupLogin`. Ogni server ha i suoi due utenti, con il nome del computer: cambiare le password di uno non ferma l'altro. Dopo aver rimosso il vecchio server, chi gestisce SQL elimina i suoi.

### Server perso

Come sopra, senza il server vecchio: Windows nuovo, `attach`, poi `activate`, che si accorge che il vecchio non risponde e chiede di ripetere con `--confirm`. Provato: 24 secondi in tutto, dopo aver preparato Windows e il certificato.

- **Tornano da soli**, perché sono nel database: strumenti, tarature, PDF, responsabili, ruoli, regole, server di posta, coda delle mail, aspetto, modelli, registro modifiche. Nessuno riceve due volte lo stesso promemoria.
- **Servono di nuovo**: il certificato del sito con la chiave privata, i gMSA autorizzati sul nuovo computer, il DNS. Se le cartelle non erano quelle iniziali, riscrivi `installDirectory` e `dataDirectory` nel file.
- **Si perdono**: i log del vecchio server. Un modulo lasciato aperto va ricaricato.

Se il vecchio dovesse riaccendersi, il database gli impedirà di scrivere.

### Cambiano server e istanza SQL

Prima lo spostamento del database dal server in uso (§11), poi il nuovo server.

## 17. Importazione dello storico

Porta nell'applicativo strumenti, tarature e documenti del vecchio programma. I file da preparare sono descritti in [FORMATO-IMPORT.md](FORMATO-IMPORT.md).

L'import si può ripetere: aggiunge ciò che manca e non modifica ciò che c'è già, documenti compresi. Se viene interrotto, rilancialo.

### Prima

1. Controlla in **Amministrazione**, **Regole** che le mail siano spente. Altrimenti partono promemoria su dati incompleti.
2. Analizza con l'antimalware la cartella dei documenti: dopo l'import sono nel database, dove l'antimalware non guarda.
3. Copia i file in `C:\ProgramData\ToolsInventory\import`. **Copia, non spostare**: un file spostato conserva i permessi di prima e i processi potrebbero non leggerlo.

4. Avvisa chi registra tarature di non farlo durante l'import, e **non registrarne prima**: il numero 1 dato dal sito sarebbe già di una taratura vecchia, e l'import si fermerebbe.

### Prova a vuoto

```powershell
schtasks /Run /TN "\ToolsInventory\import-trial"
```

Non scrive nulla nel database. Alla fine lascia in `C:\ProgramData\ToolsInventory\import-report` un file `prova-AAAAMMGG-HHMMSS.xlsx` con tre fogli:

| Foglio | Contenuto |
|---|---|
| Riepilogo | Quante righe valide ci sono nei file, quante sono già nell'archivio, quante verrebbero aggiunte |
| Errori e avvisi | File, riga, colonna e che cosa correggere. Prima quelli bloccanti, al massimo 10.000 righe |
| Quadratura | Per ogni strumento: numero di tarature, ultima taratura, sua decisione e scadenza, nei file e qui. Nella prova a vuoto "qui" è l'archivio come sarebbe dopo l'import. Prima quelli diversi |

Correggi i file e ripeti finché non restano errori bloccanti. Le differenze di scadenza vanno approvate dall'ufficio che usa gli strumenti: ognuna ha la sua spiegazione.

### Import

Con il vecchio applicativo in sola lettura e una copia recente del database:

```powershell
schtasks /Run /TN "\ToolsInventory\import"
```

L'import ripete gli stessi controlli: con un errore bloccante non scrive nulla. Il rapporto si chiama `import-AAAAMMGG-HHMMSS.xlsx` e confronta i file con ciò che c'è davvero nell'archivio. Con 5.000 strumenti e 50.000 tarature servono circa 20 secondi sulla macchina di sviluppo; i documenti aggiungono il tempo di copia.

Dopo l'approvazione, elimina i file da `import`, conserva altrove una copia dell'export e accendi le mail.

### Se il rapporto non compare

Leggi la fine del log dei processi:

```powershell
Get-Content C:\ProgramData\ToolsInventory\logs\jobs-*.log -Tail 20
```

| Messaggio | Che cosa fare |
|---|---|
| Il server è in manutenzione o non è quello attivo | Termina la manutenzione e rilancia |
| Un'altra attività è ancora in corso | Riprova più tardi. L'import aspetta già fino a 10 minuti |
| Durante l'import qualcuno ha aggiunto dal sito… | Rilancia: riprende da dove era arrivato |
| The document … is not the one that was examined | Un file è cambiato durante l'import. Rilancia: riprende da dove era arrivato |

## 18. Quando qualcosa non funziona

Parti da **Panoramica**. Se il sito non si apre, esegui `verify` sul server.

| Sintomo | Causa probabile | Che cosa fare |
|---|---|---|
| Il sito non risponde o dà 503 senza la pagina dell'applicativo | Pool fermo, gMSA non utilizzabile, `host.json` non valido | Controlla il pool in IIS e gli errori nel registro **Applicazione** e in **Sistema**. Avvia il pool |
| Il browser chiede le credenziali, o "Accesso non riuscito" | SPN del sito mancante o doppio, sito fuori dalla zona Intranet, uso dell'indirizzo IP, modalità kernel accesa in IIS | Controlla lo SPN con `setspn -Q HTTP/strumenti.example.invalid` e il criterio di gruppo `[DA VERIFICARE]`. Sul server esegui `verify` |
| "Permesso mancante" per un utente che dovrebbe entrare | Non è nel gruppo, il ruolo non ha un gruppo, non è rientrato in Windows | Controlla gruppo e pagina **Ruoli**. Fallo uscire e rientrare. L'evento 4001 dice quale pagina |
| "Permesso mancante" per tutti | Nessun gruppo associato | Associa i gruppi in **Ruoli** |
| "Servizio non disponibile" | Il database non risponde | Controlla SQL Server, rete e certificato. Il pannello resta aperto agli amministratori |
| **Database**: "Il sito non entra: SQL Server ha rifiutato l'utente o la password" | Password cambiata da altri, cartella copiata da un altro computer, utente bloccato per troppi tentativi, autenticazione mista spenta. SQL Server non dice quale | `sql-passwords` (§10) |
| "l'utente di SQL Server è bloccato", "scaduta", "disattivato" | Regole sulle password di un utente creato a mano | Lo sistema chi gestisce SQL Server. Gli utenti creati da Setup non scadono e non si bloccano |
| "ha troppi diritti" | L'utente di SQL Server ha altri ruoli o permessi, o è proprietario di qualcosa. Il messaggio li elenca | Toglili: deve avere solo `ti_web` o `ti_jobs` (§3) |
| Setup: "indica il server …, che questa installazione non ammette" | `connection\connection.json` è stato cambiato, e lo può scrivere solo il sito | Setup non ha contattato quel server. **Trattalo come un incidente**: scopri chi l'ha cambiato, poi riscrivi il server giusto |
| "Modifiche sospese" | Il database è in sola lettura | Chi gestisce SQL Server lo rimette in lettura e scrittura. Il sito riprende da solo |
| "Spazio esaurito" | Il database, il suo log o il disco di SQL Server sono pieni. Con Express il limite è 10 GB, o 50 dalla versione 2025 | Si può ancora consultare. Libera il disco, oppure sposta il database su un'altra edizione (§11) |
| "Manutenzione in corso" inattesa | Manutenzione dimenticata, o cambio di database appena fatto | Se l'ha avviata Setup o il cambio del database, prima aspetta che finisca. Altrimenti apri `/admin/manutenzione` e terminala |
| "Server non attivo" | Il computer ha cambiato nome, oppure il database appartiene a un altro server | Ripristina il nome del computer. Se non basta, controlla **Panoramica** e `connection\connection.json` |
| **Processi pianificati** in errore | Attività disattivata, gMSA senza diritti, database non raggiungibile, una parte che fallisce sempre | Controlla la manutenzione, poi `Get-ScheduledTaskInfo` e la tabella `ops.JobRun` (§8) |
| **Active Directory** non risponde | Rete, DNS o server fuori dal dominio | Il resto del sito funziona. Mancano ricerche e allineamento |
| Non parte nessuna mail | Mail spente, manutenzione, processi fermi, server di posta | Guarda **Regole**, **Panoramica** e **Invii** |
| Mail **Non inviata** | Indirizzo sbagliato, relay che rifiuta mittente o server | Leggi il dettaglio, risolvi, premi **Rimetti in coda** |
| "Questo server o questa porta non sono ammessi" | Suffisso DNS o porta non previsti all'installazione | §10 |
| La password di posta non si salva | Manca `secretsGroup`, o i gMSA non sono nel gruppo | §10, oppure un relay senza password |
| "La password salvata non è leggibile su questo server" | Il gMSA non fa parte del gruppo, o i dati vengono da un altro ambiente | Controlla il gruppo, poi riscrivi la password in **Posta** |
| "Troppe richieste" | Superato un limite al minuto: 10 certificati caricati, 20 ricerche o prove | Aspetta un minuto |
| Utente bloccato dopo il cambio di certificato | Il PC non riconosce chi lo ha emesso | Distribuisci il certificato della CA. Il browser non permette di ignorare l'avviso |
| La procedura guidata dice che un'esecuzione precedente si è interrotta | Setup ha trovato i resti di quell'esecuzione e li elenca | Premi **Installa**: prima li rimuove, poi controlla e installa |
| La procedura guidata mostra "Già installato" | L'installazione è completa | Leggi l'esito della verifica, che parte da sola |
| Setup dice che il diario è danneggiato o modificato | `setup\journal.json` alterato | Non eliminarlo subito. Scopri chi l'ha cambiato, poi segui il testo del messaggio |
| Setup: "il database appartiene già a un'installazione" | Il database è già stato usato | Per una prova usa un altro nome. Per i dati veri collega questo server con `attach` (§16) |

Se chiedi aiuto, allega `verify.txt`, versione, ora e codice di riferimento. Contengono nomi di server e account: non pubblicarli nel repository.
