# Prove che richiedono l'ambiente reale

Le esegue il committente, oppure l'agente dopo conferma (DEC-014). Non bloccano le fasi.

| # | Prova | Nata in | Quando | Perché non qui |
|---|---|---|---|---|
| HW-1 | Aprire in Excel i file XLSX di prova, anche quello con lo storico in un secondo foglio: nessun avviso di riparazione, logo non deformato, filtri e stampa | Fase 0 | Appena possibile | Excel non è installato sulla macchina di sviluppo |
| HW-2 | Accesso Kerberos a IIS con gMSA, provider `Negotiate:Kerberos`, Extended Protection. **Riuscito il 28/12/2026** per un amministratore, dopo aver spento la modalità kernel; dalla 0.26.0 lo fa Setup (DEC-144), e lo stesso giorno il committente è entrato anche dopo un'installazione da zero. Restano da provare lo stesso accesso dopo un riavvio del server, gli altri ruoli, chi è fuori dai gruppi e l'accesso da incognito | Fase 0 | Appena chiuso il blocco 1b | La macchina non è in dominio |
| HW-5 | Attività pianificata eseguita con il gMSA dei processi | Fase 1 | Come HW-2 | Come HW-2 |
| HW-6 | Active Directory con gli account veri: ricerca di gruppi e persone, assegnazione, allineamento giornaliero. Se il dominio limita la lettura agli account comuni, controllare che si trovino le persone. Una ricerca con molti risultati ne mostra 20: Samba, usato nella prova automatica, ignora questo limite | Fase 1 | Come HW-2 | Come HW-2 |
| HW-3 | Connessione a SQL con gMSA e certificato verificato | Fase 0 | Come HW-2 | Come sopra |
| HW-4 | Password di posta con DPAPI-NG legato al gruppo dei due gMSA (`secretsGroup`, Allegato C.1): salvarla dal pannello, poi farla usare all'attività pianificata | Fase 0 | Solo se il relay chiede una password | Come sopra |
| HW-7 | Invio dal relay vero: mail di prova dalla pagina Posta, poi una mail dell'attività pianificata. Controllare aspetto e logo in Outlook | Fase 3 | Quando il relay accetta la VM (D1) | In CI si usa un server vero (Postfix) con certificato verificato, ma non quello aziendale |
| HW-8 | Mappatura del vecchio database al formato canonico (FR-053), prova a vuoto e quadratura sui dati reali, con i responsabili cercati in Active Directory | Fase 5 | Quando arrivano schema ed esempi anonimizzati dell'export (D6). I dati reali restano sul server del committente | Lo schema del vecchio database non è noto |
| HW-9 | **Prima della produzione.** Passaggio a una seconda VM (kit sotto), con tempi: 30 minuti in tutto, 5 di fermo (NFR-10) | Fase 6 | Con due VM in dominio | Qui i due server sono la stessa macchina e gli account sono locali |
| HW-10 | Spostamento del database tra due istanze con una condivisione di rete, e ripristino di una copia vera in un ambiente di prova (NFR-06: entro 4 ore) | Fase 6 | Con due istanze SQL | Provato solo sulla stessa istanza |
| HW-11 | Riavvio vero del server, anche con SQL Server che parte dopo: entro 5 minuti il sito risponde senza che nessuno intervenga, e l'attività pianificata riprende | Robustezza | Con la VM di prova | Il riavvio chiuderebbe la sessione di sviluppo. Qui si riavviano solo i servizi di IIS |
| HW-12 | Un client che prova **NTLM** o Negotiate senza Kerberos verso il sito è rifiutato; con Extended Protection attiva, un token raccolto altrove non vale su un altro canale; un account **disabilitato** o tolto dal gruppo entra ancora finché vale il suo biglietto, di solito 10 ore, e poi non più | Sicurezza dominio | Come HW-2 | Senza un vero KDC l'accesso Kerberos a IIS non si prova qui |
| HW-13 | Verso il **domain controller** vero: la lettura LDAP funziona anche se il DC impone la firma, e nel traffico catturato non si leggono nomi; i rinvii verso altri domini non vengono inseguiti; una persona o un gruppo di un **altro dominio** non si trova; chi ha l'account in un altro dominio entra se sta in un gruppo del nostro | Sicurezza dominio | Come HW-6 | Qui ci sono solo un DC finto e, su GitHub, un dominio Samba |
| HW-14 | **Gruppi annidati** e **SIDHistory** portano al ruolo giusto; un utente con molti gruppi (biglietto Kerberos grande) accede, oppure riceve "Bad Request", e allora vanno alzati i limiti di Windows per le intestazioni; un gruppo cancellato e ricreato con lo stesso nome ma SID diverso non eredita il ruolo | Sicurezza dominio | Come HW-6 | Richiede le appartenenze vere di Active Directory |
| HW-15 | Dal server si raggiungono solo domain controller, SQL Server e posta: una connessione verso qualsiasi altro indirizzo, tentata con l'account dei processi, viene bloccata e registrata | Sicurezza dominio | Con la VM in dominio | Il firewall aziendale c'è solo lì |
| HW-16 | Account come in [SICUREZZA-DOMINIO.md](SICUREZZA-DOMINIO.md): gMSA senza privilegi e senza delega, un solo SPN, utilizzabili solo da questo server | Sicurezza dominio | Come HW-2 | Servono gli account veri |
| HW-17 | **Segreti (DPAPI-NG)**: salvata la password SMTP, un membro del gruppo `secretsGroup` (i due gMSA) riesce a usarla, un account fuori dal gruppo no | Sicurezza dominio | Come HW-4 | Il legame al SID del gruppo si verifica solo in dominio |
| HW-18 | Con un utente di SQL Server: istanza su un altro computer, certificato di un'autorità attendibile per il server applicativo, connessione solo cifrata | SQL Server | Con un'istanza remota | Qui le istanze sono locali e il certificato non è verificabile |

**File per HW-1:** `tests/Benchmarks/bin/Release/net10.0/samples/*.xlsx`, creati da `ToolsInventory.Benchmarks export docs/benchmark`.

## Kit per HW-9

Con una **copia ripristinata** del database, un nome di sito di prova e i due gMSA autorizzati su tutte e due le VM. I comandi sono in [operativita.md](operativita.md), §9 e §16.

| Passo | Esito atteso |
|---|---|
| Sulla prima VM: `attach --test-copy` | Ogni pagina dice "Ambiente di prova". Mail spente |
| Registrare una taratura con PDF | Salvata |
| Sulla seconda VM: `attach`, poi `verify` | "In attesa di attivazione". Un utente normale non entra |
| Avviare il cronometro, `activate` sulla seconda, cambiare il DNS di prova | Meno di 5 minuti fino al primo accesso di un utente |
| Aprire la prima VM | Entro un minuto: "Questo server non è quello attivo" |
| Sulla seconda: strumenti, PDF della taratura, ruoli, logo, modelli di export | Tutto uguale |
| `activate` sulla prima | Torna attiva; la taratura c'è ancora |
| `uninstall` su tutte e due | Restano database e certificati |
