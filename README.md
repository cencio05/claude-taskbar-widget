# Claude Taskbar Widget

> ⚠️ **Progetto di prova, sviluppato velocemente e COMPLETAMENTE VIBECODED**: tutto il codice e la documentazione sono stati scritti da un'AI (Claude Code) seguendo le mie richieste. Funziona sul mio PC, ma non è stato testato a fondo: usalo a tuo rischio.
>
> Progetto **non ufficiale**, non affiliato ad Anthropic.

> 💳 **Serve un abbonamento Claude a pagamento che includa Claude Code (Pro o superiore).**
> Con il **piano gratuito le barre dei limiti non funzionano**: vedi [Piani Claude supportati](#piani-claude-supportati).

Un piccolo widget per la barra delle applicazioni di **Windows 11** che mostra i limiti di utilizzo di Claude:
- **s**: limite della sessione (5 ore);
- **w**: limite settimanale.

![Il widget sulla barra delle applicazioni](docs/img/barra-predefinita.png)

![Stati del widget](docs/img/anteprima-stati.png)

## Piani Claude supportati

Il widget legge i limiti con lo **stesso accesso di Claude Code**, quindi serve un piano che includa Claude Code. Il pulsante dell'app Claude sulla barra funziona invece con qualsiasi piano.

| Piano | Barre dei limiti |
|---|---|
| **Gratuito** | ❌ **No.** Il piano gratuito non include Claude Code, quindi l'accesso per leggere i limiti non funziona. |
| **Pro** | ✅ Sì (testato) |
| **Max / Ultra** | ✅ Dovrebbe funzionare: stesso accesso e stessi dati (non testato) |
| **Team / Enterprise** | ⚠️ Probabilmente sì, con un posto che include Claude Code (non testato). Se il piano non ha uno dei due limiti, quella barra mostra «–». |
| **Solo chiave API** | ❌ No: il widget usa l'abbonamento, non le chiavi API |

I limiti arrivano da un indirizzo non documentato di Anthropic (lo stesso usato da Claude Code): potrebbe cambiare in qualsiasi momento, anche per i piani che oggi funzionano.

## Cosa fa

- Mostra due barre con la percentuale usata, colorate in base all'utilizzo (blu, giallo, rosso).
- Passando il mouse mostra quando si azzera ogni limite; con un clic aggiorna subito i dati.
- Facoltativo: sposta il pulsante dell'app Claude accanto al widget, trascinabile come i pulsanti di Windows.
- Colori e frequenza di aggiornamento si cambiano in [`config.jsonc`](config.jsonc).

## Installazione

Requisiti: Windows 11, [.NET 10 SDK](https://dotnet.microsoft.com/download), app desktop di Claude, **abbonamento Claude Pro o superiore** ([dettagli](#piani-claude-supportati)).

### 🤖 Con Claude Code (consigliato)

Apri Claude Code e incolla questo prompt. L'agente controlla i requisiti, installa il widget e verifica che funzioni, chiedendoti conferma prima di scaricare o installare qualcosa.

```text
Installa sul mio PC Claude Taskbar Widget: clona https://github.com/cencio05/claude-taskbar-widget
e segui passo per passo docs/INSTALLAZIONE-AGENTI-AI.md, rispettando le sue regole.
Chiedimi conferma prima di scaricare o installare qualsiasi cosa.
```

Funziona anche con altri agenti AI che usano il terminale (Codex, Copilot, …).

### A mano

```powershell
git clone https://github.com/cencio05/claude-taskbar-widget.git
cd claude-taskbar-widget
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Poi fai clic destro sul widget e scegli **«Accedi per leggere i limiti…»**.

## Documentazione

- [Guida utente](docs/GUIDA-UTENTE.md): opzioni, compromessi, file di configurazione
- [Architettura del codice](docs/ARCHITETTURA.md)
- [Installazione per agenti AI](docs/INSTALLAZIONE-AGENTI-AI.md): le istruzioni che segue il prompt di installazione
