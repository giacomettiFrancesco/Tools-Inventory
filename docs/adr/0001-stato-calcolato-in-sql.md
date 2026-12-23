# ADR 0001. Stato e scadenza calcolati in SQL dalla stessa regola C#

Data: 23/12/2026. Stato: adottata. Requisiti: FR-022, NFR-01, §5.3. Attua DEC-001.

## Decisione

Una sola espressione C# ([StatusRule.cs](../../src/ToolsInventory.Domain/Calibrations/StatusRule.cs)), compilata in memoria e tradotta in SQL da EF Core. L'ultima taratura valida arriva da un solo join. Lo stato non si salva in tabella.

## Prova

SQL Server 2019 Express locale, EF Core 10.0.16, 5.000 strumenti e 50.000 tarature sintetiche.

| Verifica | Esito |
|---|---|
| Stato e scadenza in SQL uguali ai valori noti per costruzione | 5.000 su 5.000 |
| SQL uguale a C# su dati irregolari (fine mese, valori mancanti, annullate, stesso giorno) | 3.000 su 3.000 |
| Un solo accesso alla tabella delle tarature per query | Sì, verificato da un test |
| Tempo di conteggio più pagina, 95° percentile (limite 500 ms) | 134 ms |
| Driver SQL senza i componenti Entra ID (DEC-013) | Connessione, query e streaming funzionanti |

Misure in [list.json](../benchmark/list.json).

## Limiti della misura

- Una richiesta alla volta, su una macchina con 32 processori logici. La produzione prevista ne ha 2 e fino a 50 utenti contemporanei: la prova di carico resta da fare con `scripts/bench`.
- Manca il responsabile, che aggiungerà un join nel blocco 1f.
- L'istanza locale non ha gli aggiornamenti cumulativi. La CI userà la 2019 aggiornata.

## Ripiego

Se i tempi non reggono sotto carico: data e decisione dell'ultima taratura valida copiate su `Instrument` nella stessa transazione.
