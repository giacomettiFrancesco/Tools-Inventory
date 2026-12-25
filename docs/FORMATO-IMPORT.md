# Formato di import dello storico, versione 1

Come preparare i file del vecchio applicativo. Il formato è quello di §5.6 del brief; un esempio completo, con dati inventati, è in `samples/import`. Per lanciare l'import vedi [operativita.md](operativita.md), §17.

I dati reali non vanno mai nel repository, che è pubblico.

## La cartella

| File | Contenuto | Obbligatorio |
|---|---|---|
| `instruments.csv` | Uno strumento per riga | Sì |
| `calibrations.csv` | Una taratura per riga | Sì, anche con la sola intestazione |
| `documents.csv` | Quali documenti appartengono a quale taratura, uno per riga | Sì, anche con la sola intestazione |
| `files` | I documenti, anche in sottocartelle | Solo se ci sono documenti |
| `manifest.json` | `{ "version": 1 }` | No. Se manca, vale la versione 1 |

## Regole comuni

- Testo in UTF-8, separatore `;`. La prima riga contiene i nomi delle colonne elencate qui, in qualsiasi ordine e nessun'altra. `condition_since`, `condition_note`, `loan_to`, `loan_return` e `number` possono mancare.
- Date come `2026-01-31`.
- Un testo che contiene `;`, un a capo, o che inizia con virgolette va tra virgolette. Le virgolette al suo interno si scrivono doppie: `"Sonda detta ""lunga"""`.
- Codici, identificativi e voci di elenco si confrontano come fa SQL Server: maiuscole e minuscole sono uguali, e anche `Straße` e `Strasse`. Due codici uguali bloccano; di due voci di elenco uguali resta la prima.
- Gli spazi all'inizio e alla fine dei valori non contano. Un valore vuoto significa "non registrato".
- `legacy_id` è l'identificativo nel vecchio applicativo: unico nel file, al massimo 100 caratteri, sempre lo stesso a ogni export. È ciò che rende l'import ripetibile.

## `instruments.csv`

| Colonna | Obbligatoria | Valore |
|---|---|---|
| `legacy_id` | Sì | Identificativo |
| `code` | Sì | Unico, al massimo 50 caratteri |
| `description` | Sì | Al massimo 200 caratteri |
| `type` | Sì | Al massimo 100 caratteri. Se non è negli elenchi, viene aggiunto |
| `manufacturer`, `model`, `serial`, `resolution` | No | Al massimo 100 caratteri |
| `range` | No | Al massimo 200 caratteri |
| `department`, `location` | Sì | Come `type` |
| `interval_months` | No | Da 1 a 120. **Vuoto: lo strumento non è soggetto a taratura** |
| `condition` | Sì | `in_use`, `in_calibration`, `on_loan`, `untraceable`, `out_of_service` o `retired` |
| `condition_since` | No | Da quando. Non futura |
| `condition_note` | No | Al massimo 500 caratteri, compresi i dati del prestito |
| `loan_to` | No | A chi è in prestito, al massimo 100 caratteri. Conta solo con `on_loan`: altrimenti il rapporto lo segnala e non viene importato |
| `loan_return` | No | Rientro previsto. Come `loan_to` |
| `responsible_login` | No | `DOMINIO\nome`, `nome` o `nome@dominio` |
| `notes` | No | Al massimo 4.000 caratteri |

Se un responsabile non è in Active Directory, o è di un altro dominio, lo strumento viene importato senza responsabile e il rapporto lo segnala.

## `calibrations.csv`

| Colonna | Obbligatoria | Valore |
|---|---|---|
| `legacy_id` | Sì | Identificativo |
| `instrument_legacy_id` | Sì | `legacy_id` dello strumento |
| `number` | No | Numero progressivo della taratura, da 1 a 9.999.999. Unico, anche rispetto all'archivio. Le nuove tarature ripartono dal più alto |
| `date` | Sì | Non futura, non prima del 1950 |
| `in_tolerance` | No | Esito: `true` in tolleranza, `false` fuori tolleranza |
| `suitable` | No | Decisione: `true` idoneo, `false` non idoneo |
| `operator_name` | No | Al massimo 200 caratteri |
| `notes` | No | Al massimo 2.000 caratteri |
| `due_date` | No | Scadenza calcolata dal vecchio applicativo. **Serve solo al confronto** |

Se due tarature dello stesso strumento hanno la stessa data, vale quella scritta più in basso nel file. Se arrivano con import diversi, vale l'ultima importata: la quadratura lo segnala.

## `documents.csv`

| Colonna | Obbligatoria | Valore |
|---|---|---|
| `calibration_legacy_id` | Sì | `legacy_id` della taratura. Con più documenti si ripete, una riga ciascuno, nell'ordine in cui devono comparire. Quelli aggiunti da un import successivo vanno in fondo. Al massimo 100 |
| `relative_path` | Sì | Percorso **a partire da `files`**: per `files\2025\a.pdf` si scrive `2025/a.pdf` |
| `original_name` | Sì | Nome che vedrà chi lo scarica, con l'estensione |

- Tipi ammessi: PDF, JPG, PNG, TIFF, BMP, Word, Excel, testo. Al massimo 25 MB ciascuno. Solo i PDF si aprono nel browser; gli altri si scaricano.
- Non sono ammessi percorsi assoluti, `..` e collegamenti ad altre cartelle.
- Uno stesso file può essere citato da più tarature: viene conservato una volta per ciascuna. Due file identici nella stessa taratura contano per uno.
- Un documento aggiunto in un import successivo si affianca a quelli già presenti. Se ha lo stesso nome di uno già importato ma un contenuto diverso, non viene aggiunto e il rapporto lo segnala: se è davvero un documento in più, dagli un altro `original_name`.

## Che cosa blocca l'import

Basta un errore bloccante perché non venga importato nulla. Il rapporto li elenca tutti insieme, con file, riga e colonna.

| Bloccante | Solo segnalato |
|---|---|
| Colonna mancante o sconosciuta, file non in UTF-8 | File in `files` non citato in `documents.csv`, collegamento ad altre cartelle non citato |
| | Numero di taratura molto più alto degli altri, o diverso da quello già in archivio |
| Valore obbligatorio vuoto, troppo lungo o scritto in modo errato | File chiamato PDF che non lo è: si potrà solo scaricare |
| `legacy_id`, `code` o `number` ripetuto, o già usato nell'archivio | Esito e decisione in contrasto senza note |
| Taratura di uno strumento che non c'è, documento di una taratura che non c'è | Responsabile non trovato, o con l'account disabilitato |
| Documento mancante, vuoto, troppo grande o di tipo non ammesso; più di 100 per una taratura | Mail accese durante l'import |
| Active Directory che non risponde, se ci sono responsabili | Documento diverso da quello già importato con lo stesso nome: resta il primo |
| | Documento identico a un altro della stessa taratura: ne resta uno |
| Cartella dentro `files` che non si può leggere | |
