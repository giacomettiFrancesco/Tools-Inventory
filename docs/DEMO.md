# Dimostrazione

Come mostrare l'applicativo a chi deve decidere, in circa 15 minuti. Dati, persone e certificati sono inventati.

## Preparazione

### Su questa macchina

```powershell
pwsh scripts/dev.ps1 -Demo
```

La prima volta crea il database `ToolsInventory_Demo` con 320 strumenti e circa 1.200 tarature, facendoli passare dall'import vero. Ogni ruolo ha il suo indirizzo, quindi bastano più schede dello stesso browser:

| Indirizzo | Ruolo |
|---|---|
| `http://gestore.localhost:5080` | Gestore |
| `http://operatore.localhost:5080` | Operatore |
| `http://lettore.localhost:5080` | Lettore |
| `http://amministratore.localhost:5080` | Amministratore |

Dopo una prova generale, `pwsh scripts/dev.ps1 -Demo -Fresh` ricrea tutto da capo. Le scadenze sono intorno al giorno in cui i dati vengono creati: rifallo se passano settimane.

### Su un server di prova

```powershell
pwsh scripts/dev.ps1 -DemoFiles C:\dati-demo
```

Scrive lo stesso archivio nel formato di import. Su un server installato come in [PROVA-SERVER.md](PROVA-SERVER.md), copia **il contenuto** della cartella in `C:\ProgramData\ToolsInventory\import` e, da una finestra di PowerShell come amministratore:

```powershell
schtasks /Run /TN "\ToolsInventory\import"
```

Dopo circa un minuto gli strumenti sono nel sito, e in `C:\ProgramData\ToolsInventory\import-report` c'è il rapporto. Fallo **prima** di registrare tarature a mano: i numeri dell'archivio devono essere liberi. Non ci sono responsabili, perché senza dominio nessuno può verificarli.

### Un quarto d'ora prima

- Apri le quattro schede e tieni pronto un PDF qualunque da allegare.
- Usa un browser **in italiano**: il formato delle date e "Scegli file" seguono la sua lingua. Se è in inglese, chiudi Edge e aprilo con `Start-Process msedge '--lang=it'`.
- Ingrandisci il browser al 125% se si proietta.
- Prova una volta il percorso, poi riparti con `-Fresh`.

## Percorso

| Minuti | Che cosa mostrare | Il punto |
|---|---|---|
| 2 | **Lettore**, pagina iniziale: tutti gli strumenti dell'azienda, reparto per reparto. Clic sugli scaduti di un reparto | La situazione di oggi si legge in un colpo d'occhio |
| 2 | Ricerca con parti di parole in qualsiasi ordine, per esempio `chiave 200`, poi una scheda | Dove si trova, chi ne risponde, tutta la storia con i certificati |
| 3 | **Operatore**: apri uno strumento scaduto, **Registra taratura**, allega il PDF. La scheda passa subito a "Valido" | Una schermata. Nessuna taratura senza certificato |
| 1 | Stessa pagina, allega un file che non è un PDF, rinominato `.pdf` | Viene rifiutato, e ciò che è stato scritto resta |
| 2 | **Scadenziario**: i mesi, poi il mese prossimo | Il lavoro si pianifica invece di rincorrerlo |
| 2 | **Esporta** in Excel e in PDF. Poi **Esporta**, una condizione e un modello salvato | Il documento per un audit in pochi secondi, sempre con dati aggiornati |
| 1 | Una scheda da **Gestore** e la stessa da **Lettore**, senza pulsanti di modifica | Ognuno fa solo ciò che gli spetta |
| 2 | **Amministratore**: **Aspetto** con i colori aziendali, poi **Registro modifiche**: il codice dello strumento appena tarato | Chi ha fatto che cosa e quando. Una taratura non si cancella: si annulla, con un motivo |

## Domande probabili

| Domanda | Risposta |
|---|---|
| I dati di oggi si perdono? | No: c'è un import, con una prova a vuoto e un confronto strumento per strumento. La prima prova con i dati veri è ancora da fare |
| Quanto costa? | Nessuna licenza per i componenti introdotti. Servono Windows Server e SQL Server, già presenti in azienda |
| Se il server si spegne? | Il sito riparte da solo alla riaccensione. I dati sono in SQL Server, con i backup di SQL Server |
| È sicuro? | Accesso con l'utente di Windows, ruoli, registro di ogni modifica. Due analisi di sicurezza interne; nessuna da parte di terzi |
| È pronto? | Le funzioni sì. Mancano le prove nel dominio aziendale: accesso, posta, riavvio vero, dati veri |

## Che cosa non dire

Non è ancora in uso, e nessuna prova è stata fatta nel dominio aziendale né con dati veri: finché non è stato provato, non presentarlo come già pronto per la produzione.
