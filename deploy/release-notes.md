Registro degli strumenti di misura e delle loro tarature, da installare su un server Windows con IIS e SQL Server.

**È una versione di prova:** le prove in un dominio Active Directory vero sono in corso.

## Novità

{changes}

Le versioni precedenti sono in [CHANGELOG.md](https://github.com/giacomettiFrancesco/Tools-Inventory/blob/{tag}/CHANGELOG.md).

## Installare o aggiornare

Servono Windows Server 2025 e SQL Server 2019 o successivo. Scarica `ToolsInventory.Setup.exe` e aprilo come amministratore: prima di modificare qualcosa mostra sempre che cosa farà. Lo stesso file aggiorna un'installazione esistente e sa tornare alla versione di prima.

- [Come provarlo su un server](https://github.com/giacomettiFrancesco/Tools-Inventory/blob/{tag}/docs/PROVA-SERVER.md)
- [Manuale operativo](https://github.com/giacomettiFrancesco/Tools-Inventory/blob/{tag}/docs/operativita.md)
- [Manuale utente](https://github.com/giacomettiFrancesco/Tools-Inventory/blob/{tag}/docs/manuale-utente.md)
- [Sicurezza nel dominio, per l'IT](https://github.com/giacomettiFrancesco/Tools-Inventory/blob/{tag}/docs/SICUREZZA-DOMINIO.md)

## Controllare il file

**Setup non è firmato:** Windows può mostrare un avviso. Prima di aprirlo confronta la sua impronta con quella scritta in `SHA256SUMS`:

```powershell
Get-FileHash .\ToolsInventory.Setup.exe -Algorithm SHA256
```

I file sono compilati da GitHub, non sul computer di qualcuno. Con [GitHub CLI](https://cli.github.com) si controlla da quale versione dei sorgenti vengono:

```powershell
gh attestation verify .\ToolsInventory.Setup.exe --repo giacomettiFrancesco/Tools-Inventory --signer-workflow giacomettiFrancesco/Tools-Inventory/.github/workflows/release.yml --source-ref refs/tags/{tag}
```

## Licenze

Il pacchetto contiene componenti di terzi. Alcuni file di Microsoft si distribuiscono solo come parte di questo programma e alle condizioni riportate in `THIRD-PARTY-NOTICES.txt`: **chi scarica e usa il programma le accetta**. Tools Inventory non è un prodotto Microsoft, né è approvato da Microsoft.
