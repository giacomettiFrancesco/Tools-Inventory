# Tools Inventory

Registro degli strumenti aziendali: quali sono, chi ne risponde, quali sono idonei all'uso, quali vanno tarati e quando.

**Stato:** in costruzione, Fase 2. Mancano promemoria via mail, export e import dello storico. Vedi [docs/PROGRESS.md](docs/PROGRESS.md).

## Sviluppo

Servono Windows, SDK .NET 10, PowerShell 7.6, Git, gitleaks e SQL Server Express 2019 (istanza `TIDEV1`).

```powershell
git config core.hooksPath .githooks
pwsh scripts/verify.ps1
pwsh scripts/dev.ps1 -User gestore
```

Utenti simulati: `lettore`, `operatore`, `gestore`, `amministratore`, `esterno`, `disabilitato`.

## Documenti

| File | Contenuto |
|---|---|
| [docs/BRIEF.md](docs/BRIEF.md) | Requisiti e vincoli, con gli [allegati](docs/BRIEF-ALLEGATI.md) |
| [docs/PROGETTAZIONE.md](docs/PROGETTAZIONE.md) | Progetto tecnico |
| [docs/DECISIONI.md](docs/DECISIONI.md), [docs/adr](docs/adr) | Decisioni e prove |
| [docs/DOMANDE.md](docs/DOMANDE.md) | Domande aperte |
| [THIRD_PARTY.md](THIRD_PARTY.md) | Componenti di terzi e licenze |
