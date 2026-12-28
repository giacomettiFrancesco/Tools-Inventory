# Changelog

Le versioni sotto la 1.0 servono per le prove. La 1.0 arriva dopo quelle nel dominio, elencate in [docs/TODO-HW.md](docs/TODO-HW.md).

## 0.27.0

- La ricerca degli strumenti capisce ciò che si scrive in fretta: singolare e plurale, codici senza trattini e zeri (`cal7` trova `CAL-007`), errori di battitura. Quando corregge una parola lo dice.
- Si cerca anche per reparto, ubicazione, responsabile e a chi è in prestito. Parole come `scaduti`, `in prestito` o `senza responsabile` filtrano per stato o condizione.
- Elenco e scadenziario si aggiornano mentre si scrive, con le parole trovate in evidenza. Se non c'è nulla, la pagina dice quale parola togliere.
- **Nuovo strumento** e **Modifica** hanno il campo **Responsabile**: si scrivono tre lettere del nome e si sceglie la persona.
- Nei menu a tendina non c'è più la voce vuota: finché non si sceglie si legge **Scegli…**.
- Nella pagina **Posta** utente e password compaiono solo se si dice che il server li chiede.
- Se un domain controller non risponde, le richieste in attesa hanno un limite per tutto il sito: le successive ricevono subito il messaggio, invece di accumularsi.
- L'apertura del modulo di una taratura ha un limite di frequenza, e nessuno può tenere riservati più di 100 numeri.
- L'import riconosce i responsabili scritti come `DOMINIO\utente` anche quando lo avvia un account locale del server.
- Controlli più stretti sul logo in formato JPEG.
- Il pacchetto è compilato e provato da GitHub, con un'attestazione che dice da quali sorgenti viene.
- Il database non cambia: si può tornare alla versione 0.26.0.

## 0.26.0

- Nel dominio gli utenti entrano senza interventi a mano su IIS. Prima, con le impostazioni scritte da Setup, il sito rifiutava tutti.
- La verifica finale controlla anche questa impostazione. Su un server già installato la mettono a posto l'aggiornamento e **Modifica o ripara**.
- Nella pagina **Posta** è chiaro che l'utente serve solo per accedere al server, e che non è il nome del mittente.
- Nella **Panoramica** un amministratore può accettare un'attenzione che dipende da una scelta dell'azienda: eccezioni di sicurezza, posta non configurata, mail spente. La riga diventa verde e dice chi l'ha accettata. Se la situazione cambia, l'attenzione torna. Errori, scadenze e spazio non si possono nascondere.
- I ruoli sono tre: **Lettore**, **Operatore** e **Amministratore**. L'Operatore ora fa tutto ciò che faceva il Gestore: strumenti, responsabili, elenchi, annulli, modelli condivisi. Un gruppo già associato al Gestore continua a funzionare come Operatore, finché un amministratore non lo toglie dalla pagina **Ruoli**.
- Le date si scrivono e si leggono come gg/mm/aaaa anche con un browser in un'altra lingua. Una data che non esiste viene segnalata prima dell'invio.

## 0.25.0

- Per un prestito si scrive **a chi** e, se si sa, il **rientro previsto**. La nota diventa facoltativa.
- I prestiti in ritardo sono in evidenza negli elenchi e nella scheda. La pagina iniziale dice quanti sono e li apre.
- Le due informazioni sono anche nell'export, nella scheda in PDF, nelle mail, nel registro delle modifiche e nel formato di import.
- La pagina **Aspetto** dice dove si usa ogni colore.

## 0.24.1

- Se si ripristina una copia del database fatta prima di un aggiornamento, la **Panoramica** e il monitoraggio lo segnalano e dicono come rimediare. Prima il sito risultava a posto e alcune pagine non si aprivano.

## 0.24.0

- Il sito ha una grafica nuova, nello stile delle finestre di Setup: riquadri, icone, stati come etichette, menu laterale nell'amministrazione. Pagine, indirizzi e passaggi sono gli stessi. Negli elenchi si vedono più righe.
- La pagina iniziale mostra su una scala quanti strumenti sono validi, in scadenza o scaduti. La scheda mostra il tempo tra l'ultima taratura e la scadenza.
- Con la tastiera il codice raggiunto non resta più coperto dai nomi delle colonne.

## 0.23.1

- Quando la connessione a SQL Server cade durante una lettura, il sito ne apre davvero un'altra. Prima a volte riusava quella caduta, e la pagina diceva che il servizio non era disponibile.
- Il pacchetto contiene i testi delle licenze di tutti i componenti, e un SBOM con solo ciò che viene distribuito.

## 0.23.0

- Setup ha finestre nuove: un argomento per pagina, errori accanto ai campi, prova della connessione a SQL Server, un esito per ogni passo.
- La verifica finale non segnala più un errore inesistente quando l'attività pianificata si sta ancora chiudendo.

## 0.22.0

- Registro modifiche molto più veloce nelle ricerche per autore, prima visita più leggera.
- Chi non può entrare legge con quale utente è stato riconosciuto e chi chiamare.
- Setup rifiuta un secondo comando mentre uno è al lavoro.

## Da 0.16.0 a 0.21.0

- Pagine riviste: ricerca rapida, elenchi compatti, registrazione di una taratura in una schermata, stampe da consegnare.
- Ruoli solo a gruppi specifici, con una guida per l'IT. Un domain controller che non risponde non blocca più il sito.
- SQL Server anche con utenti e password, per un'istanza fuori dal dominio.
- Il sito riparte da solo dopo più tipi di guasto. Un server perso si ricostruisce dal database.
- La posta cifrata funziona anche su un server senza Internet.

## Da 0.9.0 a 0.15.0

- Ricerca libera, prestiti, numero progressivo delle tarature, più documenti per ogni taratura.
- Più persone registrano tarature insieme senza rifiutarsi a vicenda.
- Setup può scaricare da Microsoft il componente che serve al sito.

## Fino a 0.8.0

- Strumenti, tarature con certificato PDF, scadenziario, responsabili da Active Directory, mail di promemoria, export in Excel, PDF e CSV, import dello storico, pannello di amministrazione, registro modifiche.
- Setup: installazione, aggiornamento, ritorno alla versione precedente, passaggio a un altro server, spostamento del database, rimozione.
