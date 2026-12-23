# ADR 0003. PDF con SkiaSharp, XLSX con Open XML SDK

Data: 23/12/2026. Stato: adottata. Requisiti: FR-040, FR-041, NFR-03, NFR-12, SEC-08. Sostituisce la scelta di PDFsharp-MigraDoc in §4 del brief (DEC-015).

## Contesto

Il brief indica PDFsharp-MigraDoc 6.5 come MIT. Verificato sul pacchetto, sul catalogo NuGet e sul file `LICENSE` degli autori: **dalla 6.5.0 (14/10/2026) la licenza è AGPL-3.0 oppure commerciale**. AGPL è vietata da §13.8.

| Alternativa | Licenza | Esito |
|---|---|---|
| PDFsharp-MigraDoc 6.2.4 | MIT | Scartata: ultimo rilascio 06/01/2026, dal 06/01/2027 viola la regola dei 12 mesi. Gli autori sviluppano solo la linea AGPL |
| PdfPig | Apache-2.0 | Scartata: versione 0.x |
| **SkiaSharp 4.x** | MIT | **Scelta.** Mantenuta, rilascio del 02/12/2026, genera PDF e incorpora i caratteri |

## Conseguenze

- Impaginazione della tabella scritta nel progetto: a capo, salto pagina, intestazioni ripetute, numeri di pagina (circa 250 righe in [PdfTableWriter](../../src/ToolsInventory.Infrastructure/Export/PdfTableWriter.cs)).
- Nel pacchetto entra una libreria nativa in più.
- SkiaSharp decodifica il logo. Prima passa il controllo di firma, dimensioni e peso (SEC-09): il file lo carica solo un Amministratore. Da rivedere nell'analisi di sicurezza della Fase 1.
- Carattere incluso: Source Sans 3, OFL-1.1.

## Prova

| Verifica | Esito | Limite |
|---|---|---|
| PDF di 2.000 righe con logo, il più lento di 5 | 0,4 s, 70 pagine, 684 KB | 10 s per 1.000 righe |
| XLSX di 10.000 righe con logo, il più lento di 5 | 1,1 s, 554 KB | 10 s |
| Validatore Open XML | Nessun errore | |
| Testo che sembra una formula | Resta testo | SEC-08 |

Misure in [export.json](../benchmark/export.json). PDF controllato a vista. **Il file XLSX non è stato aperto in Excel**, che qui non è installato: voce in [TODO-HW.md](../TODO-HW.md).
