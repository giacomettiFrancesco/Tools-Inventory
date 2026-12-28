# Tools Inventory

Registro degli strumenti aziendali: quali sono, chi ne risponde, quali sono idonei all'uso, quali vanno tarati e quando.

**Stato:** completo di tutte le fasi, in attesa delle prove nel dominio che precedono la 1.0. Vedi [docs/PROGRESS.md](docs/PROGRESS.md).

## Sviluppo

Servono Windows, SDK .NET 10, PowerShell 7.6, Git, gitleaks e SQL Server Express 2019 (istanza `TIDEV1`), che accetti sia account Windows sia utenti di SQL Server: altrimenti alcuni test vengono saltati, e `verify` li elenca.

```powershell
git config core.hooksPath .githooks
pwsh scripts/verify.ps1
pwsh scripts/dev.ps1 -User operatore
```

Utenti simulati: `lettore`, `operatore`, `gestore` (un altro operatore), `amministratore`, `esterno`, `disabilitato`.

## Documenti

| File | Contenuto |
|---|---|
| [docs/BRIEF.md](docs/BRIEF.md) | Requisiti e vincoli, con gli [allegati](docs/BRIEF-ALLEGATI.md) |
| [docs/manuale-utente.md](docs/manuale-utente.md), [docs/operativita.md](docs/operativita.md) | Manuale utente e manuale operativo |
| [docs/PROVA-SERVER.md](docs/PROVA-SERVER.md) | Come provarlo su un server, con e senza dominio |
| [docs/SICUREZZA-DOMINIO.md](docs/SICUREZZA-DOMINIO.md) | Sicurezza nel dominio, per chi decide l'installazione |
| [docs/DEMO.md](docs/DEMO.md) | Come mostrarlo, con dati inventati |
| [docs/PROGETTAZIONE.md](docs/PROGETTAZIONE.md) | Progetto tecnico |
| [docs/DECISIONI.md](docs/DECISIONI.md), [docs/adr](docs/adr) | Decisioni e prove |
| [docs/DOMANDE.md](docs/DOMANDE.md) | Domande aperte |
| [THIRD_PARTY.md](THIRD_PARTY.md) | Componenti di terzi e licenze |
