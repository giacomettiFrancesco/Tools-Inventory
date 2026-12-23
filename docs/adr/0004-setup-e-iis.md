# ADR 0004. Setup a passi che configura IIS con `appcmd`

> Aggiornamento del 23/12/2026: con il blocco 1b sono arrivati HTTPS, Extended Protection, diario su disco ed eseguibile unico. `uninstall` rimuove solo ciò che il diario attribuisce a Setup, con le risposte registrate allora (DEC-032). ASP.NET Core Hosting Bundle si installa da solo se il file, firmato da Microsoft, è accanto a Setup.

Data: 23/12/2026. Stato: adottata per la prova, da estendere nel blocco 1b. Requisiti: FR-070, SEC-01, SEC-18.

## Decisione

- Ogni passo ha `Check`, `Apply` e `Undo`. Tutti i controlli precedono la prima modifica; se un passo fallisce, quelli già fatti si annullano in ordine inverso.
- IIS si configura con `appcmd.exe`, già presente con il ruolo. `Microsoft.Web.Administration` è scartata: su NuGet ha una licenza proprietaria fuori elenco.
- I programmi di sistema si avviano con percorso completo e argomenti separati, senza passare da una shell. Il nome del sito accetta solo lettere, cifre e trattini.

## Prova

Su Windows Server 2025 con IIS e Hosting Bundle 10.0.16, sito su `127.0.0.1`:

| Verifica | Esito |
|---|---|
| Senza credenziali | 401 |
| Utente Windows fuori dai gruppi | 403 |
| Utente nel gruppo configurato | 200 |
| Rimozione | Nessun sito, app pool o file residuo |

**Difetto trovato dalla prova e corretto:** i file si cancellavano mentre il processo di IIS era ancora attivo. Ora si ferma l'app pool e si attende la sua uscita, al massimo 60 secondi.

## Non provato

Kerberos, gMSA, HTTPS ed Extended Protection: con un account locale IIS usa NTLM. Sono in [TODO-HW.md](../TODO-HW.md). Mancano il giornale su disco, l'eseguibile unico e le finestre guidate, previsti nel blocco 1b.
