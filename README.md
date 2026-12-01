# Claude Taskbar Widget

> ⚠️ **Progetto di prova, sviluppato velocemente e COMPLETAMENTE VIBECODED**: tutto il codice e la documentazione sono stati scritti da un'AI (Claude Code) seguendo le mie richieste. Funziona sul mio PC, ma non è stato testato a fondo: usalo a tuo rischio.
>
> Progetto **non ufficiale**, non affiliato ad Anthropic.

Un piccolo widget per la barra delle applicazioni di **Windows 11** che mostra i limiti di utilizzo di Claude:
- **s**: limite della sessione (5 ore);
- **w**: limite settimanale.

![Il widget sulla barra delle applicazioni](docs/img/barra-predefinita.png)

![Stati del widget](docs/img/anteprima-stati.png)

## Cosa fa

- Mostra due barre con la percentuale usata, colorate in base all'utilizzo (blu, giallo, rosso).
- Passando il mouse mostra quando si azzera ogni limite; con un clic aggiorna subito i dati.
- Facoltativo: sposta il pulsante dell'app Claude accanto al widget, trascinabile come i pulsanti di Windows.
- Colori e frequenza di aggiornamento si cambiano in [`config.jsonc`](config.jsonc).

## Installazione

Requisiti: Windows 11, [.NET 10 SDK](https://dotnet.microsoft.com/download), app desktop di Claude.

```powershell
git clone https://github.com/cencio05/claude-taskbar-widget.git
cd claude-taskbar-widget
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Poi fai clic destro sul widget e scegli **«Accedi per leggere i limiti…»**.

## Documentazione

- [Guida utente](docs/GUIDA-UTENTE.md): opzioni, compromessi, file di configurazione
- [Architettura del codice](docs/ARCHITETTURA.md)
- [Installazione per agenti AI](docs/INSTALLAZIONE-AGENTI-AI.md)
