# Stato del progetto

## Adesso

**Fase 0: completa, da unire in `main`.** Il repository è pubblico per decisione del committente (DEC-019). Per la pull request `dev` → `main` serve che `main` esista su GitHub.

| Task | Stato |
|---|---|
| 0.1 Hook, `dev`, tracciabilità | Fatto. Mancano le regole di `.claude/settings.json`, a cura del committente |
| 0.2 Soluzione e test di architettura | Fatto |
| 0.3 Versioni e licenze | Fatto. PDFsharp sostituito (DEC-015) |
| 0.4 `scripts/verify` | Fatto, con autotest di ogni controllo |
| 0.5 CI | Linux verde il 23/12/2026 (108 secondi). Windows verde sulla pull request n. 1 (5 minuti) |
| 0.6 Accesso simulato | Fatto |
| 0.7 Dati sintetici | Fatto |
| 0.8–0.11 Prove tecniche | Fatte, ADR 0001–0004 |

**Fase 1, blocco 1a: fatto.** Schema con migrazioni, permessi SQL dei due account, guardia su ogni scrittura, audit, matrice dei ruoli, pagine di errore, intestazioni di sicurezza, controllo dell'origine, health check. Prima pagina vera: `/elenchi/reparti`, senza stile fino al blocco 1d.

**Fase 1, blocco 1b: fatto in modalità silenziosa** (branch `feat/1b-setup`). Eseguibile unico con comandi `install`, `verify`, `uninstall` e opzione `--plan`; database creato o affidato al DBA con lo stesso script; HTTPS, reindirizzamento, Extended Protection, permessi minimi, Registro eventi, attività pianificata; 12 controlli finali, ognuno con un guasto provocato. **Mancano le finestre guidate** di FR-070.

**Prossimo passo:** finestre guidate, prova `hw` di Kerberos e gMSA (HW-2, HW-3), blocco 1c. `main` su GitHub lo crea il committente: l'agente non vi scrive direttamente.

Verificato il 23/12/2026: `scripts/verify` verde anche su un clone pulito in modalità CI, su Windows. Verifica indipendente di §13.3 fatta lo stesso giorno sulla pull request n. 1: 2 difetti seri e 12 minori. Corretti tutti tranne uno, la disinstallazione che non distingue ciò che Setup ha creato: si chiude con il diario del blocco 1b.

## Macchina di sviluppo

Windows Server 2025, **non in dominio**. IIS (sito predefinito spento), SQL Server 2019 Express `TIDEV1` e `TIDEV2` senza aggiornamenti cumulativi e senza ascolto in rete, .NET SDK 10.0.405, PowerShell 7.6.11, Git, GitHub CLI con accesso del committente, gitleaks in `C:\Tools\gitleaks`.

## Da rivedere (sicurezza)

- `SkiaSharp` decodifica il logo caricato (ADR 0003): da valutare con SEC-09 in Fase 1.
- I gruppi dei ruoli si leggono dalla configurazione: con FR-066 passano al database, tranne gli amministratori.

## Sessioni

| Data | Fatto |
|---|---|
| 23/12/2026 | Fase 0 dall'installazione degli strumenti alle prove tecniche |
| 23/12/2026 | Repository pubblico (DEC-019), primo push di `dev`, blocco 1a |
