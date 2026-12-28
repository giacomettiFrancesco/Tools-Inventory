# Sicurezza nel dominio

Per chi, nel reparto IT, decide se installare Tools Inventory su un server del dominio: che cosa chiede ad Active Directory, che cosa può e non può farvi, il caso peggiore, le impostazioni consigliate.

**Da dove viene ciò che è scritto qui:** dal codice, dalla configurazione che Setup scrive e da prove su una macchina **fuori dal dominio**. C'è anche una prova automatica contro un dominio inventato: riguarda la lettura della directory, non l'accesso al sito né i gMSA. L'applicativo non è ancora stato provato in un dominio vero: le prove da fare sono HW-2…HW-7 e HW-12…HW-17 di [TODO-HW.md](TODO-HW.md).

## In breve

- **Legge** Active Directory e non ci scrive mai. Non serve nessun diritto di amministrazione del dominio.
- Gli utenti entrano con il loro utente di Windows. L'applicativo non chiede e non conserva la loro password.
- I due account di servizio sono gMSA, senza privilegi e senza delega.
- SQL Server si raggiunge con quei due account oppure, se è fuori dal dominio, con due utenti di SQL Server senza diritti sul dominio.
- Il server parla solo con domain controller, SQL Server e, se configurato, server di posta.

## Che cosa chiede al dominio

| Serve | Perché |
|---|---|
| Due **gMSA**, uno per il sito e uno per i processi pianificati | Identità separate, con password gestita dal dominio |
| Lo SPN `HTTP/<nome del sito>` sul gMSA del sito | Accesso degli utenti con Kerberos |
| La **lettura** di utenti e gruppi, quella di ogni account del dominio | Cercare un responsabile, associare un gruppo a un ruolo, aggiornare una volta al giorno nomi e mail |
| Quattro **gruppi di sicurezza**, uno per ruolo | Dare e togliere l'accesso senza toccare l'applicativo |
| Un gruppo con i due gMSA, solo se il server di posta chiede una password | Cifrare quella password |
| Un nome DNS per il sito, un certificato per quel nome e un criterio che metta il sito nella zona Intranet dei PC | Accesso senza chiedere la password |
| Sul server, per il gMSA dei processi, il diritto di accedere come processo batch | Attività pianificata |

I ruoli si riconoscono dall'identificativo (SID) del gruppo, non dal nome.

## Che cosa può fare, e che cosa no

| Può | Non può |
|---|---|
| Leggere nome, utente, mail, reparto e stato delle persone; nome e SID dei gruppi di sicurezza | Creare, cambiare o eliminare utenti, gruppi, criteri o qualsiasi altro oggetto |
| Mostrare al massimo 20 risultati per ricerca, solo a Operatore (persone) e Amministratore (gruppi) | Ripiegare su NTLM quando legge la directory: usa solo Kerberos, con firma e cifratura del traffico |
| Scrivere nel proprio database, nei limiti dei suoi ruoli | Cambiare o eliminare tarature, certificati e registro delle modifiche: SQL Server lo nega agli account di servizio |
| Contattare SQL Server e posta, solo con i suffissi DNS e le porte scelti in Setup | Contattare altri indirizzi, anche se scritti dentro il certificato del server di posta |

Il pannello non può cambiare il gruppo degli amministratori, gli account di servizio o il certificato: serve Setup, sul server. Né il pannello né Setup accettano gruppi che contengono tutti, come Utenti del dominio. Il pannello rifiuta anche quelli predefiniti di Windows, come Administrators: ogni computer ha i suoi, con altri membri.

## Il caso peggiore

**Qualcuno prende il controllo del processo del sito.** Agisce con il gMSA del sito: legge la directory come qualsiasi utente, legge e scrive nel database dell'applicativo senza poter cambiare tarature e registro, invia mail dal server di posta configurato. Se è stata salvata una password di posta, o se SQL Server si usa con utente e password, può leggere la sua.

Come in ogni sito IIS con accesso Windows, quel processo riceve l'identità di chi visita il sito e può usarla **su quel server**. Con le tecniche note può arrivare a controllarlo tutto: considera questo caso un possibile passo verso il prossimo. Dopo un incidente ricontrolla anche i gruppi dei ruoli nel pannello: stanno nel database, dove quel processo può scrivere.

**Qualcuno prende il controllo dell'intero server**, con diritti di amministratore. Ha anche il gMSA dei processi, può impersonare chi si collega **a quel server** e può rubare le credenziali di chi ci accede con Desktop remoto o ci esegue programmi. Vale per ogni server membro del dominio.

In nessuno dei due casi l'applicativo offre diritti sul dominio. Il pericolo maggiore è un amministratore del dominio che accede a quel server. **A fermare chi volesse andare oltre sono le impostazioni qui sotto**, che dipendono dall'IT e non dal codice.

## Impostazioni consigliate

| Che cosa | Come |
|---|---|
| **Amministratori del dominio** | Mai su questo server, nemmeno per installare: a Setup basta un amministratore del server. Nemmeno sul sito, con quegli account. Impediscilo con un criterio di gruppo |
| **gMSA** | Dedicati e senza privilegi: fuori da ogni gruppo amministrativo, qui e altrove. Utilizzabili solo da questo server, e da quello di riserva se c'è |
| **Delega** | Nessuna, di nessun tipo: né sui due gMSA né sul computer, compresa quella basata sulle risorse |
| **SPN** | Solo `HTTP/<nome del sito>`, solo sul gMSA del sito |
| **Gruppi dei ruoli** | Specifici e piccoli. Controlla che non contengano, annidati, gruppi con tutti gli utenti: l'applicativo non può accorgersene. Chi può cambiarne i membri decide chi entra: pochi, e non chi ne fa parte |
| **Lettura della directory** | Se nel dominio hai svuotato il gruppo Accesso compatibile precedente a Windows 2000, dai ai due gMSA la lettura di `userAccountControl` degli utenti. Senza, le ricerche non trovano nessuno |
| **NTLM in uscita** | Bloccalo su questo server con i criteri di Windows, dopo un periodo di sola registrazione. All'applicativo non serve |
| **Uscite dal server** | Quelle che ogni server membro usa verso i domain controller (all'applicativo bastano 88 e 389), la porta di SQL Server, quella della posta (25, 465 o 587). Nessun accesso a internet |
| **Ingressi** | 443 e 80 dalle reti dei PC. L'amministrazione del server solo dalle postazioni previste |
| **IIS** | Solo `Negotiate:Kerberos`, con Extended Protection richiesta. Lo imposta Setup e `verify` lo controlla: rilancialo dopo ogni intervento su IIS |
| **Amministratori del server** | Pochi: chi amministra il server controlla l'applicativo |

## Togliere subito l'accesso a una persona

Disabilitare l'account, o toglierlo dal gruppo, **non basta subito**: il biglietto Kerberos già ottenuto vale fino alla scadenza, di solito 10 ore. È così per ogni servizio che usa Kerberos.

1. Disabilita l'account e chiudi le sue sessioni di Windows.
2. Se temi che il biglietto sia stato rubato, dal pannello, pagina Ruoli, togli per 10 ore il gruppo a cui apparteneva. Vale entro pochi secondi, ma per tutto il gruppo.
3. Per un amministratore dell'applicativo cambia il gruppo con Setup, oppure ferma il sito.

## Che cosa sorvegliare

- **Domain controller:** uso dei due gMSA da computer diversi da questo server; modifiche ai quattro gruppi dei ruoli, e alla delega dei due gMSA e del server.
- **Server dell'applicativo**, registro **Applicazione**, origine `ToolsInventory`: 4001 accesso negato, 4002 impostazione cambiata (ruoli, database, posta, manutenzione), 4003 taratura annullata, 4010 intervento con Setup, 4011 sito bloccato e riavviato. Vedi [operativita.md](operativita.md), §8.

## Come toglierlo del tutto

1. `uninstall` di Setup toglie sito, attività pianificate, programmi e impostazioni ([operativita.md](operativita.md), §13).
2. In SQL Server elimina il database e i due accessi.
3. Nel dominio elimina lo SPN, i due gMSA, i gruppi creati apposta, il nome DNS e il criterio della zona Intranet. Revoca il certificato del sito.

Dopo questi passi nel dominio non resta nulla.
