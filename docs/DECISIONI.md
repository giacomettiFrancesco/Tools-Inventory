# Decisioni tecniche

Integrano il brief dove tace, è ambiguo o due punti sono in tensione. Le decisioni del committente stanno nel brief e non si ripetono qui.

Stato: **proposta** = valida per procedere, il committente può cambiarla.

| ID | Data | Punto | Scelta | Motivo e alternative scartate | Tornare indietro |
|---|---|---|---|---|---|
| DEC-001 | 23/12/2026 | §5.3: regola unica di stato | Una sola espressione C#, compilata in memoria e tradotta in SQL da EF Core | Provata sui 9 casi del brief. Vista SQL più codice C#: due versioni da allineare. Stato salvato in tabella: cambia con la data | Vista SQL, con lo stesso test di uguaglianza |
| DEC-002 | 23/12/2026 | Chiavi nel database (Allegato C.1) e pannello usabile a SQL fermo (FR-064) | Due portachiavi: antiforgery locale sulla VM, cifrato e rigenerabile; password SMTP nel database | Con le sole chiavi nel database il modulo di FR-064 non si potrebbe inviare proprio quando serve. Sulla VM c'è un file in più rispetto a §4, ma non va conservato né migrato | Portachiavi unico, rinunciando a FR-064 con SQL fermo |
| DEC-003 | 23/12/2026 | §5.5: di una persona si salvano solo nome, mail, reparto e stato | Si salva anche il **SID** dell'account | Il ticket di accesso contiene il SID, non l'`objectGUID`: senza, "I miei strumenti" dipenderebbe da AD a ogni richiesta, contro §4. È un identificativo tecnico, da citare nel registro dei trattamenti | Ricerca in AD a ogni accesso |
| DEC-004 | 23/12/2026 | FR-074 è in fase 6 | Tabella `ops.Installation` e guardia su ogni scrittura dalla fase 1; comandi e collaudo restano in fase 6 | Aggiungerla dopo significherebbe rivedere ogni scrittura | Nessun costo: in fase 1 c'è sempre un solo server |
| DEC-005 | 23/12/2026 | FR-064: controllo della "stessa installazione" | Oltre all'identificativo si confrontano progressivo di attivazione, ultima voce di audit e conteggi. Destinazione più vecchia → rifiuto | Una copia ripristinata ha lo stesso identificativo: si perderebbero dati senza accorgersene | Trasformare il rifiuto in avviso |
| DEC-006 | 23/12/2026 | FR-062: interruttore mail spento | I messaggi si registrano come soppressi e non partono mai | Se restassero in coda, alla riaccensione partirebbero mesi di avvisi superati | Rimetterli in coda a mano da FR-034 |
| DEC-007 | 23/12/2026 | §13.7: vietate le ricerche senza indice; FR-001 chiede "contiene" | `LIKE '%…%'` ammesso solo sull'elenco strumenti, con misura in `bench` | 5.000 righe corte. Full-Text non è garantito su tutte le istanze | Full-Text dove presente |
| DEC-008 | 23/12/2026 | Con quale identità gira l'import (FR-050) | Attività pianificata su richiesta con il gMSA jobs, cartella fissa | Chi lo lancia non ha, e non deve avere, diritti sul database | Comando in Setup con l'utenza di chi lo avvia |
| DEC-009 | 23/12/2026 | FR-063: errore entro 1 minuto; §8.4: `Jobs` segnalato dopo 2 ore | Un minuto vale per ciò che si può interrogare (SQL, AD, relay). Per i processi il minuto decorre dal superamento della soglia: avviso a 35 minuti, errore a 2 ore | Un processo che gira ogni 15 minuti non può risultare fermo dopo 1 | Battito più frequente |
| DEC-010 | 23/12/2026 | §5.3 e §5.4: 30 giorni compare due volte | Due impostazioni: finestra "in scadenza" e soglie dei promemoria. Una soglia oltre la finestra è rifiutata | Lo stato "Valido" non genera promemoria: una soglia più ampia non scatterebbe mai | Impostazione unica |
| DEC-011 | 23/12/2026 | Allegato C.3: in attesa, consultazione "solo per gli amministratori" | Per consultare gli strumenti serve anche il ruolo Lettore | L'Amministratore non eredita i permessi operativi (§1) | Permesso di lettura temporaneo in attesa |
| DEC-012 | 23/12/2026 | FR-003: ritorno da "dismesso" | Ammesso al Gestore, con motivo | Serve a correggere un errore; il codice non è riutilizzabile, quindi reinserire lo strumento sarebbe impossibile | Vietarlo nella matrice delle transizioni |
| DEC-013 | 23/12/2026 | NFR-11, NFR-12: dipendenze del driver SQL | Esclusi i pacchetti Entra ID nativi, `System.*` fissati alla 10.0 | Uno è 0.x con licenza fuori elenco, altri sono sulla linea 9.0 fuori supporto. Dettagli in PROGETTAZIONE.md §13 | Aggiungerli alle eccezioni di §13.8, decisione del committente |
| DEC-014 | 23/12/2026 | §13.1 e §13.6: VM fuori dominio, nessun accesso al dominio | **Decisa dal committente:** VM di sviluppo **in dominio**. Prima di ogni prova su Active Directory e di ogni punto critico l'agente si ferma e chiede conferma | Si possono provare presto Kerberos e gMSA. Rischio accettato: un comando sbagliato o una dipendenza compromessa possono raggiungere la rete aziendale. Mitigazioni in PREPARAZIONE-VM.md | Togliere la VM dal dominio: il codice non cambia, le prove reali tornano al committente |
| DEC-015 | 23/12/2026 | §4 e Allegato D: PDFsharp-MigraDoc 6.5, indicata come MIT | **SkiaSharp 4.x** (MIT) | Dalla 6.5.0 PDFsharp è AGPL o commerciale, vietata da §13.8. La 6.2.4 è MIT ma non più mantenuta. Prova in ADR 0003 | La generazione sta in una sola classe, `PdfTableWriter` |
| DEC-016 | 23/12/2026 | SEC-03: l'accesso simulato non entra nel pacchetto | `DevAuth` è un host di sviluppo che avvia `Web`; `Web` non lo cita mai. La freccia del progetto diventa `DevAuth` → `Web` | Un riferimento condizionato in `Web` dipenderebbe da come si compila | Nessun effetto sulla produzione |
| DEC-017 | 23/12/2026 | Allegato D: Serilog, "linea stabile corrente" | `Serilog.Extensions.Logging` resta alla **10.0**, senza `Serilog.AspNetCore` | La 11 porta librerie .NET 11 (STS, vietate) e una `System.Text.Json` con vulnerabilità alta. La 10.0.0 è del 21/11/2025: supera di un mese la regola dei 12 mesi, accettata perché segue la linea LTS di .NET | Passaggio alla 12 con .NET 12 |
| DEC-018 | 23/12/2026 | Primo commit su `main`, previsto a cura del committente | Fatto in locale dall'agente, con autore `giacomettiFrancesco` e indirizzo `noreply` di GitHub | Nessuna mail personale nella storia. Niente è stato inviato | La storia locale si può rifare finché non c'è un push |
| DEC-019 | 23/12/2026 | B3 e §13.6: nessun push su repository pubblici | **Decisa dal committente:** il repository resta pubblico. Brief portato alla 1.5 | Actions senza limiti di minuti. L'hook ammette solo questo indirizzo esatto e scansiona tutta la storia prima di ogni push. Le voci "Da rivedere" e l'analisi di sicurezza diventano pubbliche: vulnerabilità aperte e sfruttabili non si descrivono nel repository | Renderlo privato: le copie già fatte da altri restano |
| DEC-020 | 23/12/2026 | Schema del blocco 1a | Una migrazione EF per ciò che serve alla Fase 1. Coda mail, promemoria, modelli di export e campi completi delle tarature arrivano con le loro fasi. I permessi dei due account stanno in uno script SQL ripetibile, applicato dopo ogni migrazione | Tabelle senza codice che le usi non si possono verificare | Le migrazioni si possono rifare finché non esiste un rilascio |
| DEC-021 | 23/12/2026 | Scritture solo tramite `IUnitOfWork` | Un unico punto verifica permesso, server attivo e manutenzione, apre la transazione e scrive l'audit. Salvare fuori da lì è un errore, documenti compresi. Le scritture in blocco o in SQL diretto aggirerebbero il controllo: un test le vieta, con eccezioni elencate e motivate. Una modifica senza i valori precedenti è rifiutata | Un controllo affidato a ogni singolo caso d'uso prima o poi si dimentica | Nessuno necessario |

## Quando l'agente si ferma e chiede (DEC-014)

Si aggiunge ai criteri di stop di §13.5. L'agente indica comando, destinazione, effetto e modo per annullarlo, poi aspetta. Una conferma vale per quella sola prova.

1. **Active Directory, anche in sola lettura:** ricerche LDAP reali, SPN, gMSA, gruppi, criteri di gruppo, prove Kerberos con utenti veri.
2. **Altri sistemi aziendali:** istanza SQL esistente, relay di posta, cartelle di rete, DNS, CA interna, vecchio applicativo.
3. **Credenziali e certificati** aziendali, in qualsiasi forma.
4. **Sicurezza della VM:** firewall, antimalware, criteri, utenti e gruppi locali. Fanno eccezione, dopo un primo consenso, gli elementi che i test del Setup creano e rimuovono da soli.
5. **Azioni irreversibili** o fuori dalla cartella del progetto.

Tutto il resto procede senza conferme: codice, test con directory simulata, SQL Server Express locale, commit su `dev`.

**Nel codice:** la directory simulata è quella predefinita. I test che toccano AD portano l'etichetta `Hw`, sono esclusi da `scripts/verify` e partono solo con un'opzione esplicita, così nessuna prova su AD può avviarsi per sbaglio.
