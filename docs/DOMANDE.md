# Domande aperte

Le domande D1–D11 del brief restano valide con le assunzioni già scritte. Qui ci sono solo lo stato dei blocchi e le domande nate dalla progettazione.

## Bloccano l'avvio della costruzione

| # | Domanda | Stato al 23/12/2026 | Raccomandazione |
|---|---|---|---|
| B2 | Serve l'approvazione interna per gli applicativi sviluppati con l'AI? | **Chiusa il 23/12/2026:** ottenuta o non richiesta, risposta del committente | Nessuna azione |
| B3 | Visibilità del repository | **Chiusa il 23/12/2026:** resta pubblico (DEC-019) | Attivare la protezione del branch `main`, ora gratuita |
| B4 | Su quale macchina si costruisce? | La Fase 0 gira su una macchina **non in dominio**, confermata dal committente. La VM in dominio (DEC-014) serve per le prove di [TODO-HW.md](TODO-HW.md) | [PREPARAZIONE-VM.md](PREPARAZIONE-VM.md) prima della fine del blocco 1b |
| B5 | Il brief 1.4 vieta ancora l'accesso al dominio (§13.6), e i limiti invalicabili prevalgono sulle decisioni | Da allineare, altrimenti una sessione futura si ferma o ignora DEC-014 | Versione 1.5 con §13.1, §13.5 e §13.6 aggiornati |
| B6 | Regole di `.claude/settings.json` (Allegato A, punto 2) | Assenti. L'agente non modifica i propri permessi. Nel frattempo valgono gli hook Git | Aggiungerle a cura del committente |

## Correzioni da riportare nel brief

- §4, §13.8, Allegati B e D: PDFsharp-MigraDoc 6.5 **non è MIT**. Dalla 6.5.0 è AGPL o commerciale. Sostituito da SkiaSharp (DEC-015).
- Allegato D: aggiungere SkiaSharp 4.x (MIT) e le dipendenze transitive di `scripts/allowed-components.json`.

## Non bloccano, con assunzione già adottata

| # | Domanda | Assunzione | Serve entro |
|---|---|---|---|
| D12 | Storico importato con decisione "non registrata": che stato ha lo strumento? | Si applica §5.3 alla lettera: conta la scadenza, quindi può risultare "Valido". La scheda e gli elenchi mostrano "decisione non registrata". L'alternativa più prudente è "Da tarare" | Fase 5 |
| D13 | Un nuovo responsabile riceve subito un promemoria per gli strumenti già in scadenza? | No: lo riceve alla soglia successiva, al massimo dopo 7 giorni se lo strumento è scaduto, fino a 23 se è appena entrato in scadenza | Fase 3 |
| D14 | Per quanto tempo si conservano le mail inviate? Contengono indirizzi e nomi | Nessuna cancellazione automatica, finché l'ufficio Qualità non conferma i tempi (D8) | Fase 6 |
| D15 | **Più documenti per taratura** | **Chiusa il 23/12/2026** dal committente: ammessi, almeno uno (DEC-074). Il convertitore dal vecchio portale li importa tutti | Nessuna azione |
| D16 | **PDF facoltativo.** L'ufficio vuole poter registrare una taratura senza PDF, spiegandolo nelle note; il brief lo rende obbligatorio (FR-020) | Resta obbligatorio, come da brief. Raccomandazione: facoltativo con note obbligatorie, se l'ufficio Qualità è d'accordo | Import definitivo |
| D17 | **Rintracciabilità e prestiti** | **Proposta realizzata il 23/12/2026** (DEC-077): tre condizioni in più, con data e nota. Da confermare con l'ufficio: "Sospeso" diventa "Fuori servizio", "Rottamato" diventa "Dismesso" | Import definitivo |
| D18 | **Numero progressivo della taratura** | **Proposta realizzata il 23/12/2026** (DEC-078): lo assegna il programma e riprende dal più alto importato. Da confermare con l'ufficio: il numero non si può scegliere a mano | Import definitivo |
| D19 | Documenti dello strumento, sottofamiglie, primario/operativo, taratura interna/esterna, data di acquisto | Nelle note; i documenti dello strumento restano fuori. Raccomandazione: aggiungere solo ciò che l'ufficio usa come filtro | Import definitivo |
| D20 | Si può aggiungere un documento a una taratura già registrata, per esempio un rapporto arrivato dopo? | No: la taratura con i suoi certificati è una prova e non cambia (§5.2). Si annulla e si registra di nuovo. L'alternativa è permettere solo l'aggiunta, con autore e data | 1.0 |
| D24 | **Numeri di taratura riservati** | Chi apre un modulo tiene un numero per 12 ore, uno per strumento (DEC-087). Chi apre apposta molti moduli può tenerne molti. Raccomandazione: lasciare così; se succede, un massimo per persona | 1.0 |
| D23 | **Colore d'accento** | **Chiusa il 25/12/2026:** resta. Dalla 0.24.0 le scale graduate, le linee del tempo e il menu del pannello lo usano; la pagina **Aspetto** ora lo dice (DEC-143) | Nessuna azione |
| D22 | **Rientro dei prestiti** | **Chiusa il 25/12/2026** dal committente: due campi, "In prestito a" e "Rientro previsto", con i ritardi in evidenza (DEC-142) | Nessuna azione |
| D21 | **Numero della taratura con più persone insieme** | **Chiusa il 23/12/2026** dal committente, che ha lasciato la scelta all'agente: il numero è riservato a chi apre il modulo (DEC-087). Da dire all'ufficio: i numeri non si ripetono mai, ma non seguono sempre l'ordine di registrazione | Nessuna azione |
