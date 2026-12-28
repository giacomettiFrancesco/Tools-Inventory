# Prova su un server

Due prove, in quest'ordine. La prima si fa in circa un'ora su qualunque server di prova. La seconda serve per arrivare alla 1.0.

| | A. Senza dominio | B. Nel dominio |
|---|---|---|
| **Serve** | Windows Server 2025 e SQL Server, anche Express, sulla stessa macchina | Anche ciò che prepara l'IT (sotto) |
| **Si prova** | Installazione, pagine, tarature con PDF, export, aggiornamento, rimozione | Accesso degli utenti veri, ricerca delle persone, mail, riavvio, secondo server |
| **Non si prova** | Accesso aziendale, ricerca di persone e gruppi, mail interne | – |
| **Dati** | Solo inventati | Solo inventati, fino all'import definitivo |

Usa un server **dedicato alla prova**, senza altri siti in IIS sulle porte 80 e 443. Conviene farne prima uno snapshot.

## A. Senza dominio

Tutti i comandi vanno in una finestra di PowerShell aperta **come amministratore**, nella cartella dove hai copiato `ToolsInventory.Setup.exe`.

> In questa prova chiunque abbia un utente su quel server è amministratore dell'applicativo e ha tutti i ruoli. Va bene solo per una prova isolata.

### 1. Certificato di prova

```powershell
$certificato = New-SelfSignedCertificate -DnsName $env:COMPUTERNAME -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddMonths(6)
Export-Certificate -Cert $certificato -FilePath .\prova.cer
Import-Certificate -FilePath .\prova.cer -CertStoreLocation Cert:\LocalMachine\Root
```

Il terzo comando fa sì che il browser di quel server si fidi del certificato. Per provare anche da un altro PC, importa `prova.cer` anche lì, tra le autorità radice attendibili.

### 2. File di risposte

Cambia `sqlServer` se la tua istanza ha un altro nome.

```powershell
[ordered]@{
  siteHost = $env:COMPUTERNAME
  certificateThumbprint = $certificato.Thumbprint
  webAccount = 'ApplicationPoolIdentity'
  jobsAccount = 'LocalService'
  administratorsGroup = 'S-1-5-32-545'
  sqlServer = '.\SQLEXPRESS'
  database = 'ToolsInventoryProva'
  allowUntrustedSqlCertificate = $true
  testEnvironment = $true
} | ConvertTo-Json | Set-Content .\prova.json
```

Se SQL Server è su **un'altra macchina** o non accetta il tuo utente di Windows, aggiungi `useSqlLogins = $true` e `sqlSetupLogin = 'nome'`: Setup chiede la password di quell'utente, che deve poter creare database e accessi, e non la conserva. Vedi [operativita.md](operativita.md), §3.

### 3. Installazione

```powershell
.\ToolsInventory.Setup.exe install --answers .\prova.json --download --plan
```

Mostra che cosa farà, senza modificare nulla. Se il server non raggiunge internet, togli `--download` e metti accanto a Setup il file dell'Hosting Bundle ([operativita.md](operativita.md), §3). Poi:

```powershell
.\ToolsInventory.Setup.exe install --answers .\prova.json --download
```

Alla fine parte la verifica. **Sono normali solo queste attenzioni:** accesso senza Kerberos, certificato di SQL Server non verificato, ambiente di prova.

### 4. Ruoli

Il pannello cerca i gruppi in Active Directory, che qui non c'è. Assegnali con SQL Server Management Studio o `sqlcmd`, solo in questa prova:

```sql
USE ToolsInventoryProva;
INSERT INTO app.RoleMapping (Role, GroupSid, GroupName)
VALUES (1, 'S-1-5-32-545', N'Users'), (2, 'S-1-5-32-545', N'Users'), (3, 'S-1-5-32-545', N'Users');
```

Aspetta dieci secondi e apri `https://NOME-DEL-SERVER` dal server stesso. Se il browser chiede le credenziali, usa quelle di Windows.

Per partire da un archivio già pieno, con 320 strumenti inventati e i loro certificati, vedi [DEMO.md](DEMO.md).

### 5. Che cosa provare

| Prova | Risultato atteso |
|---|---|
| **Tipi, reparti, ubicazioni**: aggiungi un tipo, un reparto, un'ubicazione | Compaiono nelle scelte |
| **Nuovo strumento** | La scheda dice "Da tarare" |
| **Registra taratura** con un PDF | Lo stato diventa "Valido", il PDF si riapre |
| La stessa cosa in due finestre, su due strumenti | Numeri diversi, nessun rifiuto |
| Un file che non è un PDF, rinominato `.pdf` | Rifiutato, senza perdere ciò che hai scritto |
| **Annulla la taratura** con un motivo | Resta visibile come annullata |
| Ricerca con parti di parole | Trova in codice, descrizione, matricola |
| **Esporta** in Excel e PDF | Il file si apre senza avvisi |
| **Amministrazione**, **Aspetto**: logo e colori | L'anteprima e poi il sito cambiano |
| **Registro modifiche** | Ogni operazione fatta, con autore |
| Riavvia il server | Il sito risponde da solo entro 5 minuti |

Annota ogni cosa scomoda o poco chiara, anche se non è un errore.

### 6. Rimozione

```powershell
.\ToolsInventory.Setup.exe uninstall --answers .\prova.json
```

Il database e il certificato restano: elimina `ToolsInventoryProva` da SQL Server e i due certificati `prova` dagli archivi **Personale** e **Autorità radice attendibili** del computer.

## B. Nel dominio

### Richiesta per l'IT

| # | Che cosa | Note |
|---|---|---|
| 1 | Una VM Windows Server 2025 in dominio, dedicata alla prova | 2 processori, 8 GB, disco dati da 40 GB. Una seconda VM solo per provare il passaggio di server |
| 2 | Due gMSA diversi, sito e processi, utilizzabili da quella VM | Quello dei processi con il diritto di accedere come processo batch |
| 3 | Un nome DNS per il sito e lo SPN `HTTP/<nome>` sul gMSA del sito | Un nome nuovo, non quello della VM |
| 4 | Un certificato per quel nome, con chiave privata | Emesso dalla CA aziendale, così i PC si fidano già. Va bene anche un wildcard dello stesso livello |
| 5 | Tre gruppi di sicurezza: amministratori dell'applicativo, Lettore, Operatore | Con almeno un utente di prova ciascuno |
| 6 | Un'istanza SQL Server 2019 o successiva, con TCP/IP, porta fissa, certificato e SPN `MSSQLSvc` | Permessi di chi installa: [operativita.md](operativita.md), §3 |
| 7 | Il sito nella zona Intranet dei PC di prova | Con un criterio di gruppo |
| 8 | Un server di posta che accetti la VM | Facoltativo per cominciare |

### Come procedere

1. Installa seguendo [operativita.md](operativita.md), §4, **senza** `testEnvironment`. La verifica finale non deve avere errori.
2. Fai la prima configurazione, §6. Lascia spente le mail.
3. Fai entrare un utente per ruolo, **dal suo PC**, senza che il browser chieda la password.

   Con la versione 0.25.0 o precedente il sito rifiuta tutti finché non spegni l'autenticazione in modalità kernel. Dalla 0.26.0 lo fa Setup (DEC-144): aggiorna. Se non puoi, spegnila a mano e poi riavvia i servizi web, altrimenti Windows ricorda l'impostazione di prima. Il riavvio ferma per qualche secondo **tutti** i siti di quel server:

   ```powershell
   & "$env:windir\System32\inetsrv\appcmd.exe" set config "ToolsInventory" -section:system.webServer/security/authentication/windowsAuthentication /useKernelMode:false /commit:apphost
   net stop WAS /y
   net start W3SVC
   ```
4. Ripeti le prove della parte A, punto 5.
5. Completa la tabella qui sotto. Ogni riga corrisponde a una prova di [TODO-HW.md](TODO-HW.md).

| Prova | Risultato atteso | Riga |
|---|---|---|
| Un utente entra senza password; uno fuori dai gruppi vede "Permesso mancante" con il proprio nome utente; da incognito si entra con un altro utente | Sì | HW-2 |
| Verifica: SQL Server con Kerberos e certificato verificato | Nessuna attenzione | HW-3 |
| Verifica: l'attività pianificata lavora sul database | OK | HW-5 |
| Assegna un responsabile cercandolo per nome | Trovato, con la sua mail | HW-6 |
| Apri in Excel e in Outlook un export e una mail di prova | Nessun avviso, aspetto corretto | HW-1, HW-7 |
| Riavvia la VM e poi SQL Server | Il sito torna da solo entro 5 minuti | HW-11 |
| Passaggio a una seconda VM | Meno di 5 minuti di fermo | HW-9 |

### Che cosa mandarmi

- `C:\ProgramData\ToolsInventory\setup\verify.txt`;
- la tabella compilata, con l'ora di ogni problema e il **Codice di riferimento**, se la pagina lo mostra.

Contengono nomi di server e account: non vanno nel repository, che è pubblico.
