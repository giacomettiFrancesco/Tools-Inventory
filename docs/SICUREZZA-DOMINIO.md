# Sicurezza nel dominio

Per chi, nel reparto IT, decide se installare Tools Inventory su un server del dominio: che cosa chiede ad Active Directory, che cosa può e non può farvi, il caso peggiore, le impostazioni consigliate.

**Da dove viene ciò che è scritto qui:** dal codice, dalla configurazione che Setup scrive e da prove su una macchina **fuori dal dominio**. L'applicativo non è ancora stato provato in un dominio vero: le prove da fare sono HW-2…HW-7 e HW-12…HW-17 di [TODO-HW.md](TODO-HW.md).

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

I ruoli si riconoscono dall'identificativo (SID) del gruppo, non dal nome.

## Che cosa può fare, e che cosa no

| Può | Non può |
|---|---|
| Leggere nome, utente, mail, reparto e stato delle persone; nome e SID dei gruppi di sicurezza | Creare, cambiare o eliminare utenti, gruppi, criteri o qualsiasi altro oggetto |
| Mostrare al massimo 20 risultati per ricerca, solo a Gestore (persone) e Amministratore (gruppi) | Ripiegare su NTLM quando legge la directory: usa solo Kerberos, con firma e cifratura del traffico |
| Scrivere nel proprio database, nei limiti dei suoi ruoli | Cambiare o eliminare tarature, certificati e registro delle modifiche: SQL Server lo nega agli account di servizio |
| Contattare SQL Server e posta, solo con i suffissi DNS e le porte scelti in Setup | Contattare altri indirizzi, anche se scritti dentro il certificato del server di posta |

Il pannello non può cambiare il gruppo degli amministratori, gli account di servizio o il certificato: serve Setup, sul server. Rifiuta anche di dare un ruolo a gruppi che contengono tutti, come Utenti del dominio.

## Il caso peggiore

**Qualcuno prende il controllo del processo del sito.** Agisce con il gMSA del sito: legge la directory come qualsiasi utente, legge e scrive nel database dell'applicativo senza poter cambiare tarature e registro, invia mail dal server di posta configurato. Se è stata salvata una password di posta, o se SQL Server si usa con utente e password, può leggere la sua.

**Qualcuno prende il controllo dell'intero server**, con diritti di amministratore. Ha anche il gMSA dei processi e può impersonare chi si collega **a quel server**. Vale per ogni server membro del dominio.

In nessuno dei due casi l'applicativo offre diritti sul dominio. **A fermare chi volesse andare oltre sono le impostazioni qui sotto**, che dipendono dall'IT e non dal codice.

## Impostazioni consigliate

| Che cosa | Come |
|---|---|
| **gMSA** | Dedicati e senza privilegi: fuori da ogni gruppo amministrativo, qui e altrove. Utilizzabili solo da questo server |
| **Delega** | Nessuna, di nessun tipo |
| **SPN** | Solo `HTTP/<nome del sito>`, solo sul gMSA del sito |
| **Gruppi dei ruoli** | Specifici e piccoli. Controlla che non contengano, annidati, gruppi con tutti gli utenti: l'applicativo non può accorgersene |
| **Uscite dal server** | Quelle che ogni server membro usa verso i domain controller (all'applicativo bastano 88 e 389), la porta di SQL Server, quella della posta (25, 465 o 587). Nessun accesso a internet |
| **Ingressi** | 443 e 80 dalle reti dei PC. L'amministrazione del server solo dalle postazioni previste |
| **IIS** | Solo `Negotiate:Kerberos`, con Extended Protection richiesta. Lo imposta Setup e `verify` lo controlla: rilancialo dopo ogni intervento su IIS |
| **Amministratori del server** | Pochi: chi amministra il server controlla l'applicativo |

## Che cosa sorvegliare

- **Domain controller:** uso dei due gMSA da computer diversi da questo server; modifiche ai quattro gruppi dei ruoli.
- **Server dell'applicativo**, registro **Applicazione**, origine `ToolsInventory`: 4001 accesso negato, 4002 impostazione cambiata (ruoli, database, posta, manutenzione), 4003 taratura annullata, 4011 sito bloccato e riavviato. Vedi [operativita.md](operativita.md), §8.

## Come toglierlo del tutto

1. `uninstall` di Setup toglie sito, attività pianificate, programmi e impostazioni ([operativita.md](operativita.md), §13).
2. In SQL Server elimina il database e i due accessi.
3. Nel dominio elimina lo SPN, i due gMSA e i gruppi creati apposta.

Dopo questi passi nel dominio non resta nulla.
