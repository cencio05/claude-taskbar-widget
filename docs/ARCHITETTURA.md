# Architettura del codice

Documentazione tecnica: come è fatto il widget, come funzionano i meccanismi principali e quali scelte (e limiti) ci sono dietro. Per l'uso quotidiano vedi la [guida utente](GUIDA-UTENTE.md).

## In breve

- **Linguaggio e piattaforma**: C# su .NET 10, Windows Forms, più molte chiamate dirette alle API Win32 (P/Invoke) e a qualche interfaccia COM della shell.
- **Un solo eseguibile** (`ClaudeTaskbar.exe`), senza dipendenze esterne oltre al runtime .NET Desktop.
- **Nessun servizio né privilegi di amministratore**: gira come normale processo dell'utente, avviato al login da un'attività pianificata dell'utente.

## Struttura dei file

| File | Responsabilità |
|---|---|
| `Program.cs` | Punto d'ingresso: argomenti (`--exit`, `--preview`, `--config`), istanza unica, `WidgetContext` (crea i servizi, ricrea la striscia se Explorer riparte, ricarica `config.jsonc`). |
| `StripForm.cs` | La striscia sulla barra: finestra a trasparenza per pixel, disegno, mouse (clic, trascinamento, menu), suggerimenti, sincronizzazione con la barra. |
| `TipForm.cs` | Il suggerimento in stile Windows 11 che compare sopra la barra. |
| `ClaudeApp.cs` | Tutto ciò che riguarda l'app Claude: trovare le sue finestre, avviarla, attivarla o ridurla a icona, togliere o rimettere il suo pulsante dalla barra, caricare l'icona. |
| `DesktopKeeper.cs` | Simulazione dei desktop virtuali per Claude quando il suo pulsante è tolto dalla barra. |
| `UsageService.cs` | Lettura dei limiti: credenziali OAuth, rinnovo del token, chiamata HTTP, gestione degli errori e del 429, cache, accesso tramite la CLI. |
| `WidgetConfig.cs` | Lettura e validazione di `config.jsonc`. |
| `Settings.cs` | Percorsi, stato interno persistente (`settings.json`) con migrazioni di versione, log, avvio automatico. |
| `Native.cs` | Dichiarazioni P/Invoke e interfacce COM (`ITaskbarList`, `IApplicationActivationManager`, `IVirtualDesktopManager`). |
| `config.jsonc` | Configurazione modificabile dall'utente (colori, soglie, tempi). |
| `install.ps1` | Compila, installa in `%LOCALAPPDATA%\Programs\ClaudeTaskbar`, registra l'avvio automatico e avvia il widget. |

## Come si collegano i pezzi

```mermaid
flowchart LR
    subgraph P["Processo ClaudeTaskbar.exe"]
        WC["WidgetContext<br/>Program.cs"] --> SF["StripForm<br/>la striscia"]
        WC --> US["UsageService<br/>limiti"]
        WC --> CA["ClaudeApp<br/>finestre di Claude"]
        WC --> DK["DesktopKeeper<br/>desktop virtuali"]
        WC --> CFG["WidgetConfig<br/>config.jsonc"]
        SF --> TF["TipForm<br/>suggerimento"]
        SF --> CA
        SF --> US
        SF --> DK
        DK --> CA
    end
    SF -.->|proprietario Shell_TrayWnd| TB[("Barra di Windows")]
    CA -.->|ITaskbarList, ShowWindow| CL[("App Claude MSIX")]
    US -.->|HTTPS OAuth| API[("api.anthropic.com<br/>platform.claude.com")]
    US -.->|claude auth login| CLI[("Claude Code CLI")]
    DK -.->|registro CurrentVirtualDesktop| REG[("Explorer")]
```

---

## La striscia sulla barra (`StripForm`)

### Una finestra "posseduta" dalla barra

Windows 11 non permette di aggiungere elementi personalizzati alla barra (le *deskband* non esistono più). La striscia è quindi una finestra separata, appoggiata sopra la barra:

- stile `WS_POPUP` con `WS_EX_LAYERED` (trasparenza per pixel), `WS_EX_TOOLWINDOW` (nessun pulsante sulla barra, niente Alt+Tab) e `WS_EX_NOACTIVATE` (cliccandola non ruba il focus, così il clic su Claude attivo lo riduce a icona come fanno i pulsanti veri);
- **proprietario** = `Shell_TrayWnd`, la barra stessa. Windows tiene sempre una finestra posseduta *sopra* il suo proprietario, quindi la striscia non finisce sotto la barra quando la clicchi.

> **Insidia di WinForms.** Dopo la creazione, WinForms riassegna il proprietario dei form con `ShowInTaskbar = false` a una sua finestra nascosta. `EnsureOwner()` rimette la barra come proprietario (`SetWindowLongPtr(GWLP_HWNDPARENT)`) alla creazione, alla visualizzazione e a ogni secondo.

### Posizione

A ogni secondo `Relayout()` legge il rettangolo della barra e quello di `TrayNotifyWnd`, cioè l'area di notifica, e mette la striscia subito a sinistra di quest'ultima. La scala (DPI) è quella della barra (`GetDpiForWindow`): tutte le misure del disegno sono in DIP, convertite con `S()`/`SF()`.

### Disegno

Non c'è un vero `OnPaint`: `Render()` disegna con GDI+ su una bitmap ARGB e la consegna a Windows con `UpdateLayeredWindow`. Così testo e angoli arrotondati si fondono correttamente con lo sfondo trasparente della barra (Mica/acrilico).

- Lo sfondo della striscia ha alfa **1/255**: è invisibile, ma tiene "cliccabile" tutta l'area, perché i pixel con alfa 0 lasciano passare i clic.
- I colori di evidenziazione e degli indicatori sono stati tarati sui pixel reali della barra di Windows 11. Il colore d'accento è letto da `AccentPalette`: indice 1 col tema scuro, 4 col tema chiaro.

### Pulsanti ("tile") e trascinamento

La striscia contiene una lista ordinata di `Tile`: il widget dei limiti, più il pulsante di Claude se l'opzione è attiva (`BuildTiles()`). Ogni tile ha due posizioni:
- `TargetX`, il suo posto;
- `X`, la posizione disegnata, animata verso `TargetX` con un'interpolazione esponenziale ogni 15 ms.

Il trascinamento parte dopo 6 DIP di spostamento. `Reorder()` inserisce il tile trascinato nel posto più vicino al suo centro e gli altri scivolano al loro nuovo posto. Al rilascio l'ordine viene salvato in `settings.json`.

### Indicatore animato sotto Claude

`StepIndicator()` anima due valori da 0 a 1: "aperto" (opacità) e "attivo" (larghezza da 6 a 15 DIP, colore dal grigio all'accento). Così la lineetta si allunga e si accorcia gradualmente in circa 250 ms, come in Windows 11.

### Restare in sincronia con la barra

`SyncWithTaskbar()` (a ogni secondo e a ogni cambio di finestra in primo piano):
- **nasconde** la striscia solo se la barra non è più *topmost* **e** in primo piano c'è una finestra visibile che copre tutto lo schermo. Explorer toglie lo stato *topmost* alla barra proprio quando un'app va a schermo intero;
- **ignora** lo strumento di cattura (`SnippingTool.exe`, `ScreenClippingHost.exe`), che durante uno screenshot copre lo schermo ma non è un'app a schermo intero;
- quando la barra torna, rimette la striscia sopra con `HWND_TOPMOST` e la ricorregge se mai fosse finita sotto (`IsBelowTaskbar()`).

### Menu senza pulsante sulla barra

Il menu del tasto destro è un `ContextMenuStrip` modificato (`ToolMenu`) che aggiunge `WS_EX_TOOLWINDOW`. Senza questa modifica WinForms crea il menu come finestra senza proprietario, e Windows gli dà un pulsante sulla barra appena diventa attivo.

---

## L'app Claude (`ClaudeApp`)

- **Riconoscere Claude**: un processo è Claude se il suo eseguibile termina in `\app\Claude.exe` e sta in una cartella del pacchetto `Claude_pzs8sxrjxfjjc`. Questo esclude il `claude.exe` di Claude Code, che ha lo stesso nome. Il risultato è in cache per PID (azzerata ogni 5 minuti).
- **Quali finestre contano**: le stesse che avrebbero un pulsante sulla barra, cioè finestre visibili, senza proprietario (o con `WS_EX_APPWINDOW`), non *tool window*, non *cloaked* (le finestre su altri desktop virtuali sono *cloaked*) e con un titolo.
- **Clic sul pulsante**: se Claude è attivo lo riduce a icona; se è aperto lo porta in primo piano (`SetForegroundWindow`, con `SwitchToThisWindow` come ripiego); se non è aperto lo avvia tramite `IApplicationActivationManager` con l'AUMID `Claude_pzs8sxrjxfjjc!Claude`.
- **Togliere il pulsante dal centro**: `ITaskbarList::DeleteTab`. La barra lo ricrea in certi momenti (quando la finestra viene mostrata o attivata), quindi `StripForm` lo ritoglie a ogni messaggio *shell hook* rilevante (`RegisterShellHookWindow`). Lo stesso hook segnala `HSHELL_FLASH`, cioè Claude che chiede attenzione. Alla chiusura `RestoreTabs()` lo rimette con `AddTab`.
- **Icona**: letta dagli asset del pacchetto MSIX (`Square44x44Logo.targetsize-N_altform-unplated.png`, la variante usata dalla barra), alla dimensione più vicina a 24 DIP.

## Desktop virtuali (`DesktopKeeper`)

**Il problema.** Una finestra il cui pulsante è stato tolto con `DeleteTab` non è più associata a nessun desktop virtuale: `IVirtualDesktopManager::GetWindowDesktopId` restituisce un GUID vuoto, e Windows la mostra su tutti i desktop. Rimettendo il pulsante (`AddTab`), la finestra torna ad appartenere al desktop corrente. Entrambe le cose sono state verificate su Windows 11 25H2.

**La soluzione** è una simulazione:

```mermaid
sequenceDiagram
    participant U as Utente
    participant E as Explorer
    participant R as Registro<br/>CurrentVirtualDesktop
    participant K as DesktopKeeper
    participant C as Finestra di Claude

    U->>E: Ctrl+Win+→ (cambia desktop)
    E->>R: scrive il nuovo desktop (~20 ms)
    R-->>K: RegNotifyChangeKeyValue
    alt nuovo desktop ≠ casa di Claude
        K->>C: ShowWindow(SW_HIDE) e la ricorda come "parcheggiata"
    else torno sul desktop di Claude
        K->>C: ShowWindow(SW_SHOWNA)
        K->>C: ridà il focus dopo 350 ms, se Claude era attivo
    end
    E->>E: animazione di cambio desktop (~47 ms dopo)
```

- **Desktop corrente**: Explorer lo scrive in `HKCU\…\Explorer\VirtualDesktops\CurrentVirtualDesktop` circa 20 ms dopo il comando, prima dell'animazione. Un thread in background aspetta la notifica del registro (`RegNotifyChangeKeyValue`) e passa il lavoro al thread dell'interfaccia; il controllo a ogni secondo fa da rete di sicurezza.
- **Casa di Claude** (`ClaudeDesktopId` in `settings.json`): letta dalla finestra un attimo prima di ogni `DeleteTab` (evento `TabHiding`), finché Windows la conosce ancora; altrimenti è il desktop corrente.
- **Spostare Claude**: se Claude diventa visibile su un desktop che non è la sua casa (aperto dal menu Start, da una notifica o con un clic sul suo pulsante via `TryBringHere()`), quel desktop diventa la nuova casa.
- **Robustezza**: le finestre parcheggiate sono salvate in `settings.json`, così dopo un crash il widget le ritrova. Se il desktop "casa" viene chiuso, la casa diventa il desktop corrente. Chiudendo il widget o disattivando l'opzione, `ReleaseAll()` rimostra tutto.

## Lettura dei limiti (`UsageService`)

```mermaid
flowchart TD
    T["Tick ogni secondo"] -->|"è ora (60 s)"| C{"Credenziali?"}
    C -->|no| NL["Stato: accesso mancante"]
    C -->|sì| X{"Token in scadenza?"}
    X -->|sì| RF["POST platform.claude.com/v1/oauth/token<br/>e salva il nuovo token"]
    X -->|no| G
    RF --> G["GET api.anthropic.com/api/oauth/usage"]
    G -->|200| OK["five_hour e seven_day → barre S e W<br/>e salva last-usage.json"]
    G -->|401| RF2["rinnova e riprova una volta"]
    G -->|429| RL["aspetta Retry-After<br/>dati recenti: nessun avviso"]
    G -->|errore| ER["riprova con attesa doppia<br/>fino a riprovaDopoErroreMaxMinuti"]
```

- **Credenziali**: il widget legge `%LOCALAPPDATA%\ClaudeTaskbar\auth\.credentials.json`, scritto da `claude auth login`. Il login gira con `CLAUDE_CONFIG_DIR` puntato a quella cartella, separata dalle sessioni dell'app desktop. Prima di avviare la CLI vengono rimosse dall'ambiente le variabili `CLAUDE*`/`ANTHROPIC*`. In alternativa, se esiste, viene letto in sola lettura anche `~/.claude/.credentials.json`.
- **Rinnovo del token**: stessa richiesta di Claude Code (JSON con `grant_type=refresh_token`, `client_id` di Claude Code e gli *scope* salvati). Il file viene riscritto in modo atomico (file temporaneo poi `File.Move`). I token non finiscono mai nel log.
- **Risposta**: `five_hour.utilization` e `seven_day.utilization` (percentuali) con `resets_at`. Quando l'orario di azzeramento è passato, la barra scende subito a 0% e viene programmata una nuova lettura. Se un campo manca o è `null`, per esempio su un piano senza quella finestra, `ParseWindow` restituisce `null` e la barra mostra «–». Il resto continua a funzionare.
- **Piani**: l'accesso è quello di Claude Code, che secondo la documentazione di Anthropic è disponibile solo con Pro o superiore e con i posti Team/Enterprise che lo includono. Con il piano gratuito quindi non arrivano dati. È stato provato solo su Pro. Vedi la [guida utente](GUIDA-UTENTE.md#piani-claude-supportati).
- **HTTP 429**: con letture ogni 60 secondi il server ne rifiuta circa una su quattro e risponde `Retry-After: 60`. Non è trattato come errore: si aspetta e si continua a mostrare l'ultimo dato.
- **Thread**: tutto è `async` sul thread dell'interfaccia, che non si blocca mai. È importante perché la striscia è posseduta dalla barra: un'interfaccia bloccata potrebbe rallentare anche la barra.

## Configurazione e stato

- **`config.jsonc`** (`WidgetConfig`): JSON con commenti, letto con `JsonDocument` (commenti e virgole finali ammessi). `WidgetContext.CheckConfig()` controlla ogni 2 secondi la data di modifica del file e, se cambia, lo rilegge e lo applica al volo: colori alla striscia, tempi a `UsageService`. In caso di errore tiene la configurazione precedente e mostra il messaggio nel suggerimento. Il percorso arriva, in ordine, da `--config`, da `config-path.txt` (scritto da `install.ps1`) o dalla copia accanto all'eseguibile.
- **`settings.json`** (`AppSettings`): stato interno che l'utente non tocca. Contiene l'ordine dei tile, l'opzione "Claude accanto", la casa di Claude e le finestre parcheggiate. Ha un numero di versione con migrazioni: la v4 riporta Claude al centro come scelta predefinita.

## Ciclo di vita del processo

- **Avvio automatico** (`Autostart` in `Settings.cs`): attività pianificata `\ClaudeTaskbar` creata con `schtasks /create /xml`.
  - **Configurazione dell'attività:** trigger `LogonTrigger` sul SID dell'utente con 5 s di ritardo, `InteractiveToken` (serve il desktop dell'utente), `LeastPrivilege`, `ExecutionTimeLimit PT0S`, avvio anche a batteria, `Priority 5`. La priorità predefinita delle attività è 7, cioè «sotto il normale».
  - **Amministratore:** non serve, perché l'attività gira come te e al tuo accesso.
  - **Come si attiva:** `ClaudeTaskbar.exe --autostart on|off` la crea o la cancella ed è quello che chiama `install.ps1`; il menu usa lo stesso codice.
  - **Stato nel menu:** `IsEnabled` legge `schtasks /query /xml` (circa 0,1 s all'apertura del menu) e controlla `Settings/Enabled`.
  - **Perché non la chiave `Run`:** le versioni precedenti usavano la chiave `Run` di HKCU con l'approvazione `02 00 …` in `Explorer\StartupApproved\Run`. Su un PC Windows 11 (build 26200) Explorer saltava quella voce a ogni accesso: nel registro `Microsoft-Windows-Shell-Core/Operational` mancava l'evento 9707 solo per lei, mentre le altre voci approvate partivano. La causa non è documentata, quindi il widget non dipende più da Explorer. `Autostart.Set` cancella le vecchie voci `Run`.
  - **Avvio prima della shell:** l'attività può partire prima che esista la barra delle applicazioni. `CreateStrip` allora non fa nulla, `Guard()` crea la striscia appena compare `Shell_TrayWnd`, e `ITaskbarList` viene conservato solo dopo un `HrInit` riuscito.
- **Istanza unica**: mutex `Local\ClaudeTaskbarStrip`.
- **`--exit`**: segnala l'evento `Local\ClaudeTaskbarStrip.Exit`. L'istanza in esecuzione rimostra Claude, rimette il suo pulsante e si chiude. `install.ps1` lo usa prima di sovrascrivere il programma. Terminare il processo con la forza (`Stop-Process`) salta questo passaggio.
- **Riavvio di Explorer**: `WidgetContext.Guard()` controlla ogni 2 secondi che la striscia esista e sia agganciata all'attuale `Shell_TrayWnd`; altrimenti la ricrea.
- **`--preview out.png sfondo.png x`**: disegna alcuni stati della striscia su uno screenshot della barra, senza mostrare nulla a schermo. Serve per controllare la grafica (vedi `docs/img/anteprima-stati.png`).

## Compilare e fare debug

```powershell
dotnet build -c Release                     # solo compilazione
powershell -ExecutionPolicy Bypass -File .\install.ps1   # compila, installa e riavvia
Get-Content "$env:LOCALAPPDATA\ClaudeTaskbar\widget.log" -Tail 20   # diario eventi
```

## Valori fissi e limiti noti

| Valore | Dove | Nota |
|---|---|---|
| `Claude_pzs8sxrjxfjjc` / `Claude_pzs8sxrjxfjjc!Claude` | `ClaudeApp` | Famiglia del pacchetto MSIX e AUMID dell'app Claude. |
| `9d1c250a-e61b-44d9-88ed-5944d1962f5e` | `UsageService` | `client_id` OAuth pubblico di Claude Code. |
| `api.anthropic.com/api/oauth/usage` | `UsageService` | Indirizzo non documentato: potrebbe cambiare. |
| Testi in italiano | ovunque | Nessuna localizzazione. |

Altri limiti: funziona solo sulla barra principale di Windows 11, non sulle barre degli altri monitor. Windows non conosce la striscia e non le riserva spazio.
