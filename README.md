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
