# Tools Inventory, manuale utente

Versione 0.26 del programma. Descrive ciò che esiste oggi: strumenti, responsabili, tarature, scadenziario, mail, export e pannello di amministrazione.

`[DA VERIFICARE]` indica ciò che si può confermare solo sull'ambiente reale.

## 1. Prima di iniziare

Apri il sito con Edge o Chrome da un PC aziendale, per esempio `https://strumenti.example.invalid`. Usa il nome, non l'indirizzo IP. Entri con il tuo utente di Windows: non c'è una password da scrivere `[DA VERIFICARE]`.

Il nome e il logo in alto possono essere diversi da quelli di questo manuale: li sceglie l'Amministratore.

### Cosa può fare ogni ruolo

| Cosa vuoi fare | Lettore | Operatore | Amministratore |
|---|---|---|---|
| Consultare strumenti, tarature, certificati e scadenze | Sì | Sì | No |
| Registrare e annullare una taratura | No | Sì | No |
| Creare e modificare strumenti, elenchi e responsabili | No | Sì | No |
| Usare il pannello **Amministrazione** | No | No | Sì |
| Scegliere il tema chiaro o scuro | Sì | Sì | Sì |

- I ruoli dipendono dai gruppi di Active Directory e si sommano. Un Amministratore che deve anche consultare gli strumenti ha bisogno di un secondo ruolo.
- Se cambi gruppo, esci da Windows e rientra. Solo allora il nuovo ruolo vale.
- Il **responsabile** di uno strumento non è un ruolo. È la persona che ne risponde: riceve i promemoria e trova lo strumento in **I miei strumenti**. Per aprire il sito le serve comunque un ruolo.

## 2. Gli stati di uno strumento

Lo stato si calcola da solo, ogni volta che apri una pagina. Nessuno lo scrive a mano. Se più casi sono veri, vale il primo della tabella.

| Stato | Quando | Cosa fare | Promemoria |
|---|---|---|---|
| **Dismesso** | Un Operatore lo ha dismesso | Nulla | No |
| **Fuori servizio** | Un Operatore lo ha messo fuori servizio | Nulla, finché resta fermo | No |
| **Non soggetto** | Non richiede tarature | Nulla | No |
| **Non idoneo** | L'ultima taratura valida ha decisione "Non idoneo" | Non usarlo. Serve una nuova taratura con decisione "Idoneo" | No, ma parte un avviso |
| **Da tarare** | Nessuna taratura valida e nessuna prima scadenza | Registrare la prima taratura | No, è nel riepilogo del lunedì |
| **Scaduto** | La scadenza è passata | Tararlo | Sì |
| **In scadenza** | Scade entro 30 giorni, oggi compreso | Programmare la taratura | Sì |
| **Valido** | Tutti gli altri casi | Nulla | No |

I 30 giorni sono il valore iniziale. L'Amministratore può cambiarlo.

Uno strumento **in taratura**, **in prestito** o **non rintracciabile** ha lo stato che avrebbe se fosse al suo posto: la scadenza conta lo stesso. Accanto allo stato si legge dove si trova e da quando. Di un prestito si legge fino a quando; se il rientro previsto è passato, la scritta è rossa: **In prestito oltre il**.

La **prossima scadenza** è la data dell'ultima taratura valida più l'intervallo in mesi. Se quel giorno non esiste, vale l'ultimo del mese: 31 agosto più 6 mesi dà 28 febbraio. Il giorno della scadenza lo strumento è ancora **In scadenza**; diventa **Scaduto** il giorno dopo.

## 3. Consultare

### Vedere che cosa richiede attenzione

1. Apri la pagina iniziale, con un clic sul logo.
2. **Tutti gli strumenti** dice quanti sono in tutta l'azienda, con cinque numeri: **Validi**, **In scadenza**, **Scaduti**, **Non idonei**, **Da tarare**. Sotto, gli stessi numeri per reparto.
3. Fai clic su un numero per aprire l'elenco.

Se qualche prestito doveva già essere rientrato, sotto i numeri compare **prestiti in ritardo**: fai clic per vedere quali.

Se sei responsabile di qualche strumento, in cima trovi **I miei strumenti**: i cinque più urgenti, e **Vedi tutti**.

Se sei solo Amministratore, il sito si apre sul pannello.

### Trovare uno strumento

**Se conosci il codice**, scrivilo nella casella in alto a destra, su qualsiasi pagina, e premi Invio: si apre la scheda. Va bene anche scritto in fretta: `cal7` apre `CAL-007`. Con altre parole si apre l'elenco filtrato.

**Per cercare con più filtri:**

1. Apri **Strumenti**.
2. In **Cerca** scrivi quello che ricordi: l'elenco si aggiorna mentre scrivi. Puoi anche scegliere **Tipo**, **Reparto**, **Ubicazione**, **Responsabile**, **Stato** e **Condizione**.
3. Compaiono solo gli strumenti che rispettano tutte le scelte, 50 per pagina. All'inizio ci sono i più adatti alle parole che hai scritto, che nell'elenco sono in evidenza.
4. Per ordinare, fai clic sul titolo di una colonna. Un secondo clic inverte l'ordine.
5. Sopra e sotto la tabella ci sono i numeri di pagina: la prima, l'ultima e quelle vicine.

**Che cosa puoi scrivere in Cerca:**

| Scrivi | Trovi |
|---|---|
| `corsoio 150`, `150 cors` | Le parole in qualsiasi ordine, anche a metà |
| `calibri` | Anche "calibro": singolare e plurale sono uguali |
| `cal7` | `CAL-007`: trattini e zeri non servono |
| `calbro` | "calibro": se nessuno strumento ha quella parola, cerca la più simile e te lo dice |
| `calibri montaggio rossi` | Anche per reparto, ubicazione, responsabile, costruttore, matricola, modello, tipo, a chi è in prestito |
| `calibri scaduti`, `in prestito`, `senza responsabile` | Gli stati e le condizioni valgono come filtri |
| `"scaduti"` | Tra virgolette, proprio quella parola |
| `c*soio` | `*` vale per qualsiasi testo |

I numeri non vengono mai corretti: `150` non trova 160. Se non c'è nulla, la pagina propone quale parola togliere.

Per vedere solo gli strumenti che sono al loro posto, scegli la condizione **In uso**. Per l'elenco dei prestiti scegli **In prestito**: l'export può avere anche le colonne **In prestito a**, **Rientro previsto**, **Condizione dal** e **Nota sulla condizione**.

I filtri in uso compaiono sotto i campi: fai clic su uno per togliere solo quello. **Togli tutti** li toglie insieme. In **Responsabile**, la voce **Nessuno** trova gli strumenti non assegnati; **Nessuno, o persona non più attiva** aggiunge quelli di persone il cui account non funziona più.

I filtri restano nell'indirizzo della pagina. Copialo per mandare la stessa vista a un collega: la vedrà solo se ha un ruolo.

### Leggere la scheda

Fai clic sul codice. La scheda mostra in alto stato e scadenza, con una scala che va dall'ultima taratura alla scadenza e segna il giorno di oggi. Seguono i dati e tutte le tarature; in fondo, chi è stato responsabile e i cambi di condizione. I campi vuoti sono elencati in **Non compilati**. La taratura che decide lo stato ha la scritta **Ultima**. Quelle annullate sono barrate.

### Aprire un certificato

Nella tabella **Tarature**, un clic sul nome del file apre il PDF in un'altra scheda del browser. **Scarica** lo salva sul PC.

### Vedere le scadenze dei prossimi mesi

1. Apri **Scadenziario**. All'inizio elenca gli strumenti scaduti e in scadenza.
2. Fai clic su **Scaduto** o **In scadenza** per vedere solo quelli.
3. In **Scadenze per mese**, fai clic su un numero per vedere gli strumenti di quel mese. ✕ indica un mese passato: quegli strumenti sono scaduti. ▶ indica il mese in corso.

Qui ci sono solo gli strumenti **Scaduto**, **In scadenza** e **Valido**. Gli altri stati non hanno una scadenza da rispettare: cercali da **Strumenti**.

### Cambiare il tema

1. Fai clic sul tuo nome utente, in alto a destra.
2. Scegli **Chiaro**, **Scuro** o **Come il sistema**.
3. Premi **Salva**.

La scelta vale solo per te, su ogni PC.

## 4. Registrare una taratura (Operatore)

Prepara i certificati in PDF: almeno uno, al massimo dieci. La dimensione massima è scritta sotto il campo: 25 MB in tutto, salvo un limite più basso deciso dall'Amministratore.

1. Apri la scheda dello strumento e premi **Registra taratura**. In alto c'è il **Numero della taratura**, unico per tutti gli strumenti. È riservato a te per 12 ore: puoi scriverlo nei PDF con calma, anche se intanto altri registrano. Se chiudi e riapri il modulo dello stesso strumento lo ritrovi. Se non lo usi, dopo 12 ore passa a un'altra taratura: per questo i numeri non sono sempre in ordine di registrazione.
2. Controlla la **Data della taratura**: è proposta quella di oggi. Può essere passata, non futura. Sotto, **Nuova scadenza** dice quale sarà con quella data, secondo la decisione.
3. Scegli l'**Esito**: **In tolleranza** o **Fuori tolleranza**.
4. Scegli la **Decisione**: **Idoneo** o **Non idoneo**. È la decisione, non l'esito, a stabilire se lo strumento si può usare.
5. Se serve, scrivi le **Note**.
6. In **Certificati in PDF** scegli il file. Per aggiungerne altri ripeti la scelta: quelli già scelti restano. L'elenco sotto il campo mostra che cosa verrà salvato; **Togli** ne elimina uno.
7. Controlla tutto e premi **Registra**.

**Molte tarature di seguito.** Filtra l'elenco o lo scadenziario, apri il primo strumento e registra la taratura con **Registra e passa a**: il pulsante porta il codice dello strumento che viene dopo nella pagina. In alto leggi che cosa hai appena registrato. All'ultimo strumento della pagina il pulsante non c'è: torna all'elenco. **Se avevi filtrato per stato, per esempio gli scaduti, riparti dalla prima pagina:** quelli appena tarati sono usciti dall'elenco e gli altri si sono spostati avanti. Il pulsante manca anche se hai aperto la scheda in un'altra finestra del browser.

**Che cosa succede dopo.** Torni alla scheda, con la nuova taratura, lo stato e la scadenza aggiornati. Come operatore resta scritto il tuo utente. Se la decisione è **Non idoneo** e la taratura è la più recente, parte un avviso (vedi §7).

**Esito e decisione in contrasto.** Puoi registrare uno strumento fuori tolleranza ma idoneo, o in tolleranza ma non idoneo. Le note diventano obbligatorie e devi spuntare la conferma che compare sotto le scelte.

**Tarature con data vecchia.** Lo stato segue la taratura valida con la data più recente. A parità di data vale l'ultima registrata. Una taratura più vecchia entra nello storico e non cambia lo stato.

**Se il numero è stato assegnato a un'altra taratura.** Capita se salvi dopo più di 12 ore, o da una pagina già usata. Non viene salvato nulla e la pagina mostra il numero nuovo: se quello vecchio è scritto nei PDF, correggili prima di riprovare.

**Se compare un errore.** Correggi i campi segnalati e riprova: ciò che hai scritto e i PDF scelti sono ancora lì. Se è caduta la connessione, riprova dalla stessa pagina: se la taratura era già arrivata, non viene registrata due volte. Fa eccezione il cambio di numero: controlla che nei PDF non ci sia quello vecchio e sceglili di nuovo.

### Perché una taratura non si modifica

**Controlla che i certificati ci siano tutti** prima di premere **Registra**: dopo non se ne possono aggiungere.

La taratura e i suoi certificati sono una prova: chi la legge tra anni deve trovare ciò che è stato scritto quel giorno. Per questo nessuno può correggerla o cancellarla, nemmeno l'Amministratore dal pannello.

Un errore si rimedia con l'annullo. La taratura sbagliata resta visibile e barrata, con motivo, autore e data. Poi se ne registra una nuova.

## 5. Annullare una taratura (Operatore)

1. Apri la scheda dello strumento.
2. Nella riga della taratura premi **Annulla taratura**.
3. Controlla che sia quella giusta: i certificati si aprono da lì. **L'annullo non si può togliere.**
4. Scrivi il **Motivo** e premi **Annulla la taratura**.

**Che cosa succede dopo.** Torna a contare la taratura valida precedente: stato e scadenza si ricalcolano. Senza altre tarature valide conta la **Prima scadenza**; se manca, lo strumento diventa **Da tarare**. Se la precedente era non idonea, lo strumento diventa **Non idoneo** e parte l'avviso.

Registra subito la taratura corretta, se c'è.

## 6. Gestire gli strumenti (Operatore)

### Preparare gli elenchi

Tipi, reparti e ubicazioni servono prima di creare uno strumento.

1. Apri **Tipi, reparti, ubicazioni** e scegli **Tipi di strumento**, **Reparti** o **Ubicazioni**.
2. Scrivi il nome in **Nuovo tipo**, **Nuovo reparto** o **Nuova ubicazione** e premi **Aggiungi**. Per un tipo puoi indicare l'**Intervallo predefinito, in mesi**.

Per correggere una voce premi **Modifica** nella sua riga, correggi e premi **Salva**. Si modifica una voce alla volta. Se intanto un collega ha cambiato la stessa voce, il programma te lo dice e non salva. Il numero accanto alla voce apre gli strumenti che la usano. Le voci non si eliminano: togli la spunta da **Utilizzabile** e non si potranno più scegliere. Gli strumenti che le usano le conservano.

Cambiare l'intervallo di un tipo non modifica gli strumenti esistenti.

### Creare uno strumento

1. In **Strumenti** premi **Nuovo strumento**.
2. Compila **Codice**, **Descrizione**, **Tipo**, **Reparto** e **Ubicazione**: sono obbligatori.
3. In **Responsabile** scrivi almeno tre lettere del nome e scegli la persona dall'elenco che compare. Puoi lasciarlo vuoto e pensarci dopo.
4. Lascia la spunta su **Soggetto a taratura** se va tarato. L'**Intervallo di taratura, in mesi** va da 1 a 120; se lo lasci vuoto vale quello del tipo, scritto accanto a ogni voce dell'elenco dei tipi.
5. Se conosci già la data entro cui tararlo, scrivila in **Prima scadenza**. Vale finché non registri una taratura.
6. Premi **Salva**.

Le date si scrivono come **gg/mm/aaaa**, per esempio 31/12/2026: le barre compaiono da sole. L'icona accanto apre il calendario.

Lo strumento nasce **In uso**. Un codice non si può riutilizzare, nemmeno dopo la dismissione.

### Modificare uno strumento

1. Dalla scheda premi **Modifica**.
2. Correggi i dati, anche il **Responsabile**, e premi **Salva**. **Esci senza salvare** torna alla scheda. Se lasci la pagina in un altro modo con modifiche non salvate, il browser chiede conferma.

Se intanto un collega ha modificato lo stesso strumento, un avviso ti dice che non è stato salvato nulla. Apri la scheda aggiornata e confronta: se premi di nuovo **Salva**, valgono i tuoi dati.

### Prestiti, fuori servizio, dismissione

1. Nella scheda, accanto a **Condizione** o a **Nota sulla condizione**, premi **Cambia**. Scegli la nuova condizione in **Cambia in**.
2. In **Dal** correggi la data, se il cambio è avvenuto prima di oggi.
3. Per un prestito scrivi a chi in **In prestito a** e, se lo sai, il **Rientro previsto**. Il giorno del rientro il prestito è ancora in tempo.
4. Scrivi il **Motivo o nota**, facoltativo per un prestito, e premi **Salva la condizione**.

| Condizione | Scadenza e promemoria |
|---|---|
| **In uso** | Sì |
| **In taratura**, **In prestito**, **Non rintracciabile** | Sì: lo strumento resta nello scadenziario |
| **Fuori servizio**, **Dismesso** | No |

Se un prestito passa a un altro o si allunga, scegli di nuovo **In prestito (aggiorna)**: i dati di prima sono già scritti, cambia quelli nuovi. Al rientro scegli **In uso**. La scheda conserva tutti i passaggi. Il programma non gestisce prenotazioni.

Uno strumento non si elimina mai: si dismette. Resta consultabile e può tornare in uso. Su uno strumento dismesso non si registrano tarature.

### Assegnare un responsabile

Si può scegliere quando si crea o si modifica lo strumento. Per cambiare solo quello:

1. Nella scheda, accanto a **Responsabile**, premi **Cambia**.
2. Scrivi almeno 3 caratteri del nome, dell'utente o della mail e premi **Cerca**. Compaiono al massimo 20 persone, solo con l'account attivo.
3. Premi **Assegna** accanto alla persona giusta.

**Lascia senza responsabile** toglie l'assegnazione. Lo storico conserva tutti i periodi.

Il nuovo responsabile non riceve una mail subito. Se lo strumento sta per scadere o è scaduto, riceve il prossimo promemoria previsto.

### Passare tutti gli strumenti da una persona a un'altra

1. In **Strumenti** premi **Riassegna in blocco**. Se l'elenco è filtrato su una persona, parti già da lei.
2. Accanto alla persona attuale premi **Riassegna**.
3. Cerca la nuova persona e premi **Scegli** accanto al suo nome.
4. Leggi quanti strumenti passano, da chi e a chi, poi conferma.

Passano tutti gli strumenti, anche quelli dismessi, oppure nessuno. Se intanto il numero è cambiato, il programma te lo dice e chiede di confermare di nuovo. **Dopo non si distinguono più da quelli che la persona aveva già.**

### Sistemare gli strumenti di chi è uscito dall'azienda

Accanto al nome compare **account disabilitato** o **non più in Active Directory**. Il controllo avviene una volta al giorno. I promemoria di quegli strumenti vanno agli indirizzi del riepilogo finché non scegli un'altra persona.

## 7. Le mail

Le mail partono solo dopo che l'Amministratore le ha accese. Il programma prepara e invia ogni quarto d'ora. Promemoria e riepilogo partono dalle 7:00 del mattino.

**Gli indirizzi del riepilogo** li scrive l'Amministratore nella pagina **Regole**. Avere il ruolo Operatore non basta per ricevere quelle mail.

| Mail | Quando | A chi |
|---|---|---|
| Promemoria | 30 giorni prima, 7 giorni prima, il giorno della scadenza, poi ogni 7 giorni finché è scaduto | Al responsabile. Agli indirizzi del riepilogo, se il responsabile manca, ha l'account disabilitato o non ha un indirizzo mail |
| Riepilogo settimanale | Il lunedì, anche se è tutto a posto | Agli indirizzi del riepilogo |
| Strumento non idoneo | Quando lo strumento lo diventa, entro circa un quarto d'ora, a qualsiasi ora | Agli indirizzi del riepilogo e al responsabile |

- I giorni sono i valori iniziali: l'Amministratore può cambiarli.
- Il promemoria è uno solo al giorno per persona. Elenca gli strumenti che oggi hanno raggiunto un nuovo termine, non tutti quelli già segnalati. Il quadro completo è in **I miei strumenti**.
- Se il server resta fermo qualche giorno, arriva solo il promemoria più recente.
- Il riepilogo elenca scaduti, in scadenza, non idonei, da tarare e senza un responsabile attivo.
- Non rispondere: sono messaggi automatici.

## Esportare in Excel, PDF o CSV

**Da un elenco.** In **Strumenti** o in **Scadenziario** filtra come ti serve, poi scegli **Excel**, **PDF** o **CSV**. Il file contiene le stesse righe, nello stesso ordine. Mentre lo prepara, la pagina lo dice: non serve premere di nuovo. Alla fine compare **File scaricato** con il nome del file.

**Stampare la pagina che vedi.** Usa Ctrl+P: escono solo i dati, con i filtri in uso. Un elenco stampato così contiene le righe di quella pagina; per averle tutte scegli **PDF**. Da **Strumenti** puoi avere anche l'elenco per responsabile e lo storico delle tarature.

**Scegliendo tutto.** Apri **Esporta**.
1. In **Nuova condizione su** scegli un campo e premi **Aggiungi**. Completa la condizione, per un elenco spuntando una o più voci, e premi **Aggiorna l'anteprima**. Finché è vuota la pagina scrive **Non conta ancora**.
2. Spunta le colonne e ordinale con le frecce **Su** e **Giù**.
3. Scegli titolo, contenuto, pagina e ordine. I pulsanti per scaricare il file sono in alto a destra, in **3. Il file**.

Con **Solo lo storico tarature** le colonne sono fisse.

Per esportare solo alcune righe, spuntale nell'anteprima: la scelta resta anche cambiando pagina. Se cambi una condizione la scelta si annulla, e la pagina lo dice.

**Modelli.** Scrivi un nome e premi **Salva il modello**: conserva condizioni, colonne, ordine e titolo, e ogni volta ricalcola i dati. I primi cinque, a cominciare dai tuoi, sono in cima a **Esporta**, tutti in **Modelli**; quelli di tutti hanno la scritta **condiviso**: da lì **Excel** e **PDF** danno subito il file. Solo un Operatore può condividerne uno con tutti.

**Scheda di uno strumento.** Nella scheda premi **Scheda in PDF**: contiene tutto lo storico, anche le tarature annullate.

Un PDF contiene al massimo 2.000 righe. Ogni export viene registrato: chi, quando e con quali filtri.

## 8. Amministrare (Amministratore)

Apri **Amministrazione**. La prima configurazione e i problemi del server sono nel [manuale operativo](operativita.md). Qui ci sono le attività di ogni giorno.

| Voglio | Pagina | Che cosa faccio |
|---|---|---|
| Sapere se tutto funziona | **Panoramica** | Leggo stato e dettaglio di ogni componente |
| Dare o togliere un ruolo a una persona | Nessuna | Chiedo a chi gestisce Active Directory di cambiare il gruppo |
| Cambiare il gruppo di un ruolo | **Ruoli** | **Cambia**, cerco il gruppo, **Assegna** |
| Cambiare nome, logo, colori o tema | **Aspetto** | Vedi sotto |
| Cambiare i giorni dei promemoria, chi riceve i riepiloghi o la dimensione massima dei PDF | **Regole** | Modifico e premo **Salva** |
| Spegnere le mail | **Regole** | Tolgo la spunta da **Invia le mail** e premo **Salva** |
| Controllare se una mail è partita | **Invii** | Guardo stato e dettaglio |
| Bloccare il sito per un intervento | **Manutenzione** | **Attiva la manutenzione** |
| Sapere chi ha cambiato che cosa | **Registro modifiche** | Scrivo il codice dello strumento, oppure filtro per data e autore |

### Cambiare l'aspetto

1. In **Aspetto** modifica testi, colori e immagini.
2. Premi **Salva la bozza e mostra l'anteprima**. La vedi solo tu.
3. Se va bene premi **Pubblica**, altrimenti **Continua a modificare**.

I colori si scrivono come `#2F5D8C`. Se uno non si legge bene, il sistema ne usa una tonalità più chiara o più scura e te la mostra. I colori degli stati non cambiano.

Per tornare indietro premi **Ripristina** in **Versioni pubblicate**: vale subito, per tutti. Restano le ultime 10 versioni e l'**Aspetto originale**.

### Capire lo stato di una mail

| Stato in **Invii** | Significato |
|---|---|
| **In attesa** | Parte alla prossima esecuzione. Se c'è già stato un errore, il dettaglio dice quando riprova |
| **Inviata** | Il server di posta l'ha accettata. Non prova che sia arrivata |
| **Non inviata** | Rifiutata, oppure senza successo per 24 ore. Risolvi la causa e premi **Rimetti in coda** |
| **Trattenuta** | Era in coda o da preparare mentre le mail erano spente. Non partirà mai |

Quando riaccendi le mail non partono quelle vecchie. Dalle 7:00 successive ognuno riceve la situazione del giorno; il riepilogo arriva il lunedì dopo.

### Leggere il registro delle modifiche

La colonna **Che cosa è cambiato** mostra solo i campi diversi, da come erano a come sono. In **Dati registrati**, riga per riga, trovi il contenuto completo con i nomi tecnici. In **Codice dello strumento** scrivi il codice per intero: trovi tutto ciò che lo riguarda, cioè dati, condizione, responsabili, tarature, certificati e annulli. Se il codice è cambiato usa quello di adesso. Persone, reparti e strumenti hanno il nome di oggi; il numero registrato è in **Dati registrati** e si cerca in **Numero interno**. Il registro non si può modificare.

## 9. Domande frequenti

**Perché non vedo un pulsante?**
Perché il tuo ruolo non lo prevede: guarda la tabella in §1. **Registra taratura** manca anche quando lo strumento è dismesso. Se il ruolo ti serve, contatta l'amministratore di sistema. Se l'hai appena ottenuto, esci da Windows e rientra.

**Vedo "Permesso mancante".**
Il tuo utente non ha un ruolo, oppure la pagina ne richiede un altro. La pagina dice con quale utente ti ha riconosciuto: se ne hai un altro abilitato, apri il sito in una finestra in incognito e accedi con quello. Se incognito non chiede nome e password, tieni premuto Maiusc, tasto destro sull'icona del browser, **Esegui come altro utente**. Succede anche aprendo un collegamento ricevuto da un collega.

**Il browser mi chiede utente e password.**
Non è normale. Controlla di usare il nome del sito e non l'indirizzo IP, poi avvisa il reparto ICT.

**Ho sbagliato una taratura.**
Non si modifica. Annullala, scrivendo il motivo (§5), poi registrane una nuova con i dati giusti.

**Ho annullato la taratura sbagliata.**
L'annullo non si toglie. Registra di nuovo la taratura, con la stessa data e lo stesso PDF, e spiega nelle note che cosa è successo.

**Ho premuto Registra due volte.**
Lo stesso invio crea una sola taratura. Controlla la scheda.

**Perché lo strumento è "Valido" se l'esito è "Fuori tolleranza"?**
Perché la decisione è "Idoneo". Il motivo è nelle note della taratura.

**Ho registrato una taratura ma lo stato non cambia.**
Ce n'è un'altra con data più recente: è quella con la scritta **Ultima**. Oppure lo strumento è fuori servizio.

**Non ricevo le mail.**
Controlla, nell'ordine:
1. sei il responsabile dello strumento? Deve comparire in **I miei strumenti**;
2. oggi ha raggiunto un nuovo termine? Tra un promemoria e l'altro passano giorni;
3. il messaggio è nella posta indesiderata?
4. chiedi all'Amministratore se le mail sono accese e che cosa dice la pagina **Invii**.

Se non ricevi il riepilogo del lunedì, il tuo indirizzo manca nella pagina **Regole**: chiedi all'Amministratore.

**Ricevo promemoria per uno strumento già tarato.**
La taratura non è stata registrata, è annullata, oppure riguarda un altro codice. Il promemoria smette quando la nuova scadenza è lontana.

**Ricevo promemoria per uno strumento che non è più mio.**
Chiedi a un Operatore di assegnarlo a un'altra persona.

**Il file viene rifiutato.**
Il messaggio dice perché: non è un PDF, è vuoto, è lo stesso documento già scelto con un altro nome, oppure i file sono più di dieci o troppo grandi tutti insieme. Rinominare un altro file in `.pdf` non basta.

**Perché uno strumento non è nello scadenziario?**
È non idoneo, da tarare, fuori servizio, dismesso o non soggetto. Lo trovi in **Strumenti**.

**Non posso eliminare uno strumento.**
È voluto. Cambia la sua condizione in **Dismesso**.

**Vedo "Manutenzione in corso" o "Servizio non disponibile".**
Durante la manutenzione la pagina si riapre da sola. Per l'altro messaggio riprova tra qualche minuto. Se stavi salvando, controlla poi se il dato c'è.

**Vedo un "Codice di riferimento".**
Comunicalo all'amministratore di sistema, con l'ora e ciò che stavi facendo. Serve a trovare l'errore.
