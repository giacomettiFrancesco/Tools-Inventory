# ADR 0002. Documenti nel database, letti e scritti in streaming

Data: 23/12/2026. Stato: adottata. Requisiti: FR-020, FR-021, NFR-02, §13.7.

## Decisione

EF Core caricherebbe il documento intero in memoria. [SqlDocumentStore](../../src/ToolsInventory.Infrastructure/Persistence/SqlDocumentStore.cs) usa ADO.NET sulla **stessa connessione e transazione** del `DbContext`: taratura e PDF si salvano insieme o per niente. Fuori da una transazione la scrittura è rifiutata.

L'hash SHA-256 si calcola prima dell'inserimento, dal file temporaneo del caricamento, perché sulla tabella è negato `UPDATE`.

## Prova

Documenti da 25 MB, memoria campionata con raccolta forzata ogni 5 ms.

| Verifica | Esito |
|---|---|
| Memoria in uso oltre la base, scrittura / lettura | 0,1 MB / 0,2 MB |
| Tempo massimo, scrittura / lettura | 286 ms / 173 ms |
| Contenuto riletto identico (SHA-256) | Sì |
| Transazione annullata | Nessun documento |

Misure in [document.json](../benchmark/document.json). Il tempo di rete tra VM e istanza SQL non è compreso.
