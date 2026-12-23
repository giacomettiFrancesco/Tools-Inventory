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
