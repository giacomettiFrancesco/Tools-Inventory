# Preparazione della VM di sviluppo in dominio

A cura del committente. Attua DEC-014. Questa VM serve a **costruire e provare**: non è la VM di produzione.

## 1. Macchina

| Voce | Valore consigliato |
|---|---|
| Sistema | Windows Server 2025 con interfaccia grafica, come la produzione. In alternativa Windows 11 Pro |
| Risorse | 4 vCPU, 16 GB di RAM, 120 GB di disco (ci girano insieme SQL Server, IIS, build e browser) |
| Unità organizzativa | Una dedicata alle prove, senza criteri di produzione se possibile |
| Snapshot | Uno a VM pronta. Tornare a uno snapshot vecchio può rompere la relazione con il dominio: si ripara con `Test-ComputerSecureChannel -Repair` |

## 2. Account: la misura più importante

**La VM sta in dominio, l'agente no.** Claude Code si avvia da un **account locale** della VM, amministratore locale, non da un'utenza di dominio.

- Un comando eseguito per sbaglio non ha così un'identità utente aziendale con cui presentarsi ad AD, cartelle di rete o SQL.
- Non è una barriera completa: un amministratore locale può arrivare a usare l'identità del computer. Per questo il computer non deve avere diritti particolari nel dominio.
- Per le prove su AD si usa un'utenza di dominio **di prova**, senza privilegi, solo dopo la conferma.
- Sulla VM non si salvano password aziendali e non si accede mai con un'utenza di amministratore di dominio.

## 3. Rete

| Direzione | Regola |
|---|---|
| Verso Internet | GitHub, NuGet, download ufficiali Microsoft e Playwright, servizi di Claude |
| Verso i domain controller | Porte standard di dominio |
| Verso SQL di produzione, cartelle di rete, vecchio applicativo | **Bloccato** |
| Verso il relay di posta | Bloccato fino alla fase 3 |
| In ingresso | Solo accesso remoto del committente |

## 4. Software

- SDK .NET 10 e ASP.NET Core Hosting Bundle 10
- PowerShell 7.6 LTS, Git, GitHub CLI, gitleaks
- IIS con autenticazione Windows
- SQL Server Express, due istanze locali
- App desktop Claude

I browser di Playwright li installa lo script di progetto.

## 5. Repository

1. Renderlo privato e fare il primo commit: Allegato A, punti 1 e 2.
2. Aggiungere a `.claude/settings.json` le regole qui sotto, accanto a `deny`. Fanno chiedere conferma per i comandi AD più comuni. Riconoscono solo i comandi scritti così: sono un aiuto, non una barriera.
3. Accesso a GitHub con un token limitato a questo repository (§13.1).

```json
"ask": [
  "PowerShell(Get-AD*)", "PowerShell(New-AD*)", "PowerShell(Set-AD*)",
  "PowerShell(Add-AD*)", "PowerShell(Remove-AD*)", "PowerShell(Install-ADServiceAccount*)",
  "PowerShell(setspn*)", "PowerShell(nltest*)", "PowerShell(dsquery*)",
  "Bash(setspn*)", "Bash(nltest*)", "Bash(dsquery*)"
]
```

## 6. Da chiedere in anticipo a chi gestisce AD

Non servono per iniziare, ma hanno tempi lunghi e servono a fine blocco 1b:

- due gMSA **di prova** (web e processi), e un gruppo che li contiene;
- la VM tra i computer autorizzati a usarli;
- un nome DNS di prova, lo SPN `HTTP/<nome>` sul gMSA web e un certificato della CA interna;
- quattro gruppi di prova, uno per ruolo, e un utente di prova per ciascuno.

## 7. Pronta quando

- [ ] Accesso con l'account locale funzionante
- [ ] Repository privato e clonato, regole presenti
- [ ] Software del punto 4 installato
- [ ] SQL di produzione e cartelle di rete **non** raggiungibili dalla VM
- [ ] Snapshot creato
