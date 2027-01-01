# MonitorX

Applicazione desktop locale per Windows 10/11 x64 per individuare possibili cause di rallentamenti, durante il lavoro e il rendering.

## Avvio

Richiede .NET 8 SDK. Da PowerShell nella cartella del repository:

```powershell
dotnet restore
dotnet run --project src/MonitorX
```

Per creare un eseguibile autonomo:

```powershell
dotnet publish src/MonitorX -c Release -r win-x64 --self-contained true
```

L'eseguibile sarà nella cartella `src/MonitorX/bin/Release/net8.0-windows/win-x64/publish`.

## Versione 0.1.1

- Campionamento ogni secondo (intervallo obiettivo, non garantito): CPU, RAM, GPU, VRAM, attività disco e sensori disponibili tramite LibreHardwareMonitor.
- Grafico ultimi 60 campioni, processi CPU più attivi, report JSON locale, segnalazione manuale scatti.
- Diagnostica su richiesta: eventi di errore e critici di Windows, voci Run e cartelle Avvio, spazio libero dei volumi.
- Nessun invio di telemetria, nessuna modifica automatica al sistema, nessuna richiesta automatica di privilegi.
- I valori non esposti dai driver sono indicati come N/D. Alcuni sensori richiedono privilegi elevati o driver compatibili. Il rilevamento SMART e delle temperature dei dischi dipende dall'hardware.
- Le soglie sono indicative: un carico alto non implica un guasto. Il campionamento non cattura necessariamente micro-scatti inferiori a un secondo.
- La lista avvio è parziale: non include tutti i servizi, le attività pianificate o lo stato effettivo di ciascuna voce.
- Il report contiene nomi di processi, dettagli del PC ed eventi potenzialmente privati: controllarlo prima di condividerlo.

## Novità 0.1.1

- Schede navigabili ad alto contrasto, barre e scrollbar scure.
- Temperatura nulla o non plausibile indicata come N/D; frequenza CPU se esposta.
- Contatori Windows indipendenti dalla lingua per l'attività dei dischi fisici, velocità di lettura/scrittura, latenza media delle operazioni completate e coda I/O. Servono due campioni; contatori non esposti o azzerati sono N/D. L'attività della dashboard è il massimo tra i dischi fisici rilevati, con fallback ai sensori hardware.
- La latenza è media e non indica necessariamente un guasto; può essere N/D se non si sono conclusi trasferimenti.

## Verifica

Build automatica Windows tramite GitHub Actions. Prima versione sperimentale: validare sensori e prestazioni su Windows reale prima di utilizzarla per conclusioni diagnostiche.

## v0.1.2
- Diagnostica hardware, dischi e contatori di affidabilità esposti da Windows; N/D e valori grezzi non dimostrano lo stato SMART completo.
- Avvio: eventi 100 Windows e FwPOSTTime indicativo; non confondere i due tempi. Stato avvio da StartupApproved dove disponibile, non inventario completo di Task Manager.
- Inventario programmi dal registro, ricerca cartelle realmente vuote su percorso selezionato, nessuna cancellazione; limiti e accessi negati segnalati.
- Benchmark CPU SHA-256 locale, non confrontabile con Cinebench o render video.
- Check aggiornamenti via GitHub Releases (repo pubblico o accessibile senza login); checksum SHA-256, installazione separata in LocalAppData, conferma prima di avviare. Non è una firma Authenticode. Avvia la nuova versione dal percorso indicato o dal menu Start. Nessun aggiornamento elevato.
- I report possono contenere nomi programmi, percorsi e registri: condividere solo dopo verifica.

## v0.1.3
Modalità leggera predefinita (2 s, 5 s minimizzata), processi ogni 6/12 s; modalità dettagliata ogni secondo. Il report riporta modalità e orario dei processi, che possono essere meno recenti. I picchi brevi possono sfuggire. Il pulsante amministratore usa UAC e riavvia l'app dopo conferma; esportare prima il report. Per tornare in modalità standard riaprire normalmente. Installazione aggiornamenti solo non elevata.

## v0.1.4
Inventario servizi su richiesta, ricerca per nome/percorso, correlazioni indicative agli errori SCM recenti; dettagli avvio eventi 101–110. Programmi: MSI verificati via registro e disinstallazione interattiva solo in modalità normale; altri programmi tramite Impostazioni Windows. Analisi spazio in sola lettura (dimensioni logiche, limiti 200.000 elementi/45 s, salta reparse/offline, cancellabile), top 100 file, sottocartelle; report con risultati parziali. Contatori affidabilità via associazione fisica, partizioni, piano energia, paging e TRIM in sola lettura. Non disabilita servizi né cancella file. Il report contiene percorsi, programmi, eventi: condividere solo dopo verifica.

## v0.1.5
Scheda Driver: inventario PnP, versione/data/INF/firma/stato e codici problema; cronologia locale delle modifiche rilevate (non data di installazione effettiva). Ricerca online Windows Update su richiesta via WUA, candidati associati tramite ID hardware quando esposti. PnPUtil enum-devices /drivers per pacchetti compatibili locali del dispositivo selezionato. Eventi hardware/driver recenti e link ufficiali produttori. Non installa, disinstalla o esegue rollback dei driver; disponibilità o data non sono prova di stabilità. Report include ID dispositivo e dettagli eventi, da condividere solo dopo verifica.


## v0.1.6
Download dei driver selezionati direttamente tramite Windows Update Agent, in cache Windows; installazione separata e opzionale, solo come amministratore e previa conferma (eventuale licenza mostrata prima dell'accettazione). Verifica ID, revisione e applicabilità prima di agire; niente riavvio automatico, niente installazione automatica da parte di MonitorX. Windows Update mantiene il proprio comportamento indipendente. Operazione in background, segnalazione esito/HRESULT e riavvio, log sessione nel report. Non scarica direttamente dai siti OEM e non decide quale driver sia più stabile. Aggiornamento MonitorX da GitHub: pulsante esplicito, progresso download quando noto, verifica checksum e installazione in modalità standard.


## v0.1.7
Pulizia avanzata in sola lettura: cartelle di primo livello non associabili all'inventario, cache note (dimensioni logiche parziali), riferimenti locali mancanti in servizi, Run/RunOnce e azioni pianificate, nessuna eliminazione. Non dimostra che un elemento sia orfano: software portatile, app Store, plugin e dati possono non figurare nel registro. Ricerca duplicati su cartella scelta, hash SHA-256 di file di dimensione uguale, limiti 10.000 elementi, 64 MiB/file, 512 MiB letti, 45 secondi, risultati parziali. Sensori: filtri, unità, min/media/max sui campioni validi della sessione, ID individuali; sensori AMD non esposti restano N/D. Benchmark SHA-256 versione 2 (non confrontare direttamente con 0.1.6), durata rapida/60 s/5 min/15 min, annullamento, cronologia locale, piano energia, timeline, interruzione a 90°C solo con sensore valido; monitoraggio esterno obbligatorio per test lunghi se sensore assente. Test sintetico non certifica stabilità. Nessun cambio automatico di sistema.


## v0.1.8
Copia report JSON completo, riepilogo compatto e dati della scheda negli appunti; nessun invio automatico, i report possono contenere dati privati. Inventario attività pianificate (stato, autore, azioni, ultima/prossima esecuzione, HRESULT e trigger esposti, filtri); disattivazione individuale come amministratore previa conferma solo per famiglie di programmi dismessi e tutte le azioni con eseguibile locale mancante. Attività Microsoft, sicurezza e ASUS protette. Ripristino solo per modifiche effettuate da MonitorX e definizione non cambiata, registro locale prima della modifica; nessuna eliminazione o avvio task. Per altri casi aprire Utilità di pianificazione. Pulizia: più esclusioni di sistema/plug-in, ultima modifica, dimensione su richiesta (limiti e accessi negati), apertura cartella e lista di esclusione persistente per percorsi selezionati. Nessuna cancellazione automatica. Dati non esposti e risultati parziali non dimostrano che un elemento sia orfano.
