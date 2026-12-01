# Guida all'installazione per agenti AI

Istruzioni operative per un **agente AI** (Claude Code, Codex, Copilot, …) che deve installare il widget sul PC Windows di un utente. Ogni passo ha un comando PowerShell e il risultato atteso. Esegui i passi in ordine e fermati se una verifica fallisce.

## Regole da rispettare

1. **L'accesso all'account lo fa l'utente.** Non inserire credenziali, non completare il login nel browser, non leggere né stampare il contenuto di `.credentials.json`. Puoi solo verificare che il file **esista**.
2. **Chiudi il widget solo con `--exit`**, mai con `Stop-Process`, salvo emergenze. `--exit` rimette il pulsante di Claude sulla barra e rimostra la finestra di Claude se era nascosta.
3. **Non modificare `settings.json`** (`%LOCALAPPDATA%\ClaudeTaskbar\`): è lo stato interno. Le personalizzazioni vanno in `config.jsonc`.
4. **Chiedi prima di attivare l'opzione «Claude accanto al widget».** Ha compromessi sui desktop virtuali (vedi [guida utente](GUIDA-UTENTE.md#1-claude-al-centro-o-accanto-al-widget)). Di default resta spenta.
5. **Avvisa l'utente** che `install.ps1` aggiunge l'avvio automatico: un'attività pianificata `ClaudeTaskbar` che gira con il suo utente e parte al suo accesso. Non servono privilegi di amministratore.
6. **Se l'utente deve installare qualcosa** (per esempio .NET 10 SDK), chiedi il permesso prima di scaricarlo.

## 1. Verifica i prerequisiti

```powershell
(Get-CimInstance Win32_OperatingSystem) | Select-Object Caption, BuildNumber
```
Atteso: `Caption` contiene **Windows 11** e `BuildNumber` è ≥ 22000. Su Windows 10 il widget non è supportato: fermati.

```powershell
dotnet --list-sdks
```
Atteso: almeno una riga `10.x.x`. Se manca, chiedi all'utente di installare il .NET 10 SDK, per esempio con `winget install Microsoft.DotNet.SDK.10`.

```powershell
Get-AppxPackage Claude | Select-Object Name, PackageFamilyName
```
Atteso: `PackageFamilyName` = `Claude_pzs8sxrjxfjjc` (app desktop di Claude, pacchetto MSIX). Se manca, il widget dei limiti funziona comunque, ma il pulsante di Claude no: chiedi all'utente se vuole installare l'app desktop.

```powershell
$cli = @("$env:USERPROFILE\.local\bin\claude.exe") + (Get-ChildItem "$env:LOCALAPPDATA\Claude-Data\claude_pzs8sxrjxfjjc\claude-code" -Recurse -Filter claude.exe -ErrorAction SilentlyContinue).FullName
$cli | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
```
Atteso: un percorso a `claude.exe` (Claude Code CLI, standalone o incluso nell'app desktop). Serve per l'accesso che legge i limiti. Se è vuoto, chiedi all'utente di installare Claude Code.

**Piano Claude (chiedilo all'utente, non si può verificare da qui):** le barre dei limiti richiedono un abbonamento che includa Claude Code.

| Piano | Cosa fare |
|---|---|
| Pro | Procedi. È il piano su cui il widget è stato provato. |
| Max / Ultra | Procedi: stessi dati, non ancora provato. |
| Team / Enterprise | Procedi solo se il posto dell'utente include Claude Code. Avvisalo che non è stato provato e che una barra può mostrare «–» se il piano non ha quel limite. |
| Gratuito, o solo chiave API | **Avvisa l'utente prima di installare:** le barre dei limiti non funzioneranno, funzionerà solo il pulsante dell'app Claude. Installa solo se lo vuole comunque. |

Dettagli: [guida utente, Piani Claude supportati](GUIDA-UTENTE.md#piani-claude-supportati).

## 2. Scarica il codice

```powershell
git clone https://github.com/cencio05/claude-taskbar-widget.git "$env:USERPROFILE\claude-taskbar-widget"
Set-Location "$env:USERPROFILE\claude-taskbar-widget"
```
Atteso: la cartella contiene `install.ps1`, `config.jsonc` e `ClaudeTaskbar.csproj`. Puoi scegliere un'altra cartella: il widget leggerà `config.jsonc` da lì.

## 3. Installa e avvia

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```
Atteso, alla fine dell'output:
```
Installed and started: C:\Users\<utente>\AppData\Local\Programs\ClaudeTaskbar\ClaudeTaskbar.exe
Configuration file: <cartella del progetto>\config.jsonc
```
Lo script chiude un'eventuale versione precedente con `--exit`, compila con `dotnet publish`, copia il programma, scrive `config-path.txt`, registra l'avvio automatico (`ClaudeTaskbar.exe --autostart on`) e avvia il widget tramite `explorer.exe` (così parte con un ambiente pulito, come al login). Rieseguirlo è sicuro: aggiorna l'installazione.

## 4. Verifica che funzioni

```powershell
Get-Process ClaudeTaskbar | Select-Object Id, Path
Get-Content "$env:LOCALAPPDATA\ClaudeTaskbar\widget.log" -Tail 5
```
Atteso: un processo in `...\Programs\ClaudeTaskbar\ClaudeTaskbar.exe`. Nel log, righe recenti `config loaded from …` e `started`.

Per verificare che la striscia sia visibile sulla barra:
```powershell
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
'@
$h = [W.U]::FindWindow([NullString]::Value, 'Claude Taskbar'); "trovata: $($h -ne [IntPtr]::Zero)  visibile: $([W.U]::IsWindowVisible($h))"
```
Atteso: `trovata: True  visibile: True`.

Per verificare l'avvio automatico:
```powershell
schtasks /query /tn ClaudeTaskbar /xml | Select-String 'LogonTrigger|<Command>|<Enabled>'
Get-Content "$env:LOCALAPPDATA\ClaudeTaskbar\widget.log" | Select-String 'autostart' | Select-Object -Last 1
```
Atteso: `<LogonTrigger>`, il percorso di `ClaudeTaskbar.exe` e nessun `<Enabled>false</Enabled>`; nel log `autostart: on (logon task)`.

Puoi provare l'attività senza riavviare: chiudi il widget con `--exit`, poi esegui `schtasks /run /tn ClaudeTaskbar`. Il processo deve ripartire con padre `svchost.exe` e priorità `Normal`. La prova definitiva è disconnettersi e riaccedere: il log deve contenere una nuova riga `started` pochi secondi dopo l'accesso.

> Se fai screenshot dello schermo e risultano **neri**, probabilmente lo schermo è bloccato: verifica con `Get-Process LogonUI` (se esiste, lo schermo è bloccato). Mentre è aperta un'app a schermo intero il widget è nascosto di proposito.

## 5. Accesso per leggere i limiti (lo fa l'utente)

Di' all'utente:

> Fai clic destro sul widget accanto all'orologio → **«Accedi per leggere i limiti…»**. Si aprono un terminale e il browser: accedi con il tuo account Claude, poi chiudi il terminale.

Non avviare tu `claude auth login` dalla tua shell: se sei un agente Claude Code, le tue variabili d'ambiente `CLAUDE_*` verrebbero ereditate. Il widget le toglie da solo quando lancia il login dal menu.

Verifica dopo l'accesso, attendendo fino a circa 60 secondi:
```powershell
Test-Path "$env:LOCALAPPDATA\ClaudeTaskbar\auth\.credentials.json"
(Get-Content "$env:LOCALAPPDATA\ClaudeTaskbar\last-usage.json" -Raw | ConvertFrom-Json) | Select-Object SessionPct, WeekPct, FetchedAt
```
Atteso: `True`, e poi percentuali con un `FetchedAt` recente. **Non** leggere `.credentials.json`.

## 6. Personalizzazione (facoltativa)

Modifica `config.jsonc` nella cartella del progetto: tutte le chiavi sono documentate nel file e nella [guida utente](GUIDA-UTENTE.md#il-file-di-configurazione-configjsonc). Il widget lo rilegge da solo entro 2 secondi. Verifica:
```powershell
Get-Content "$env:LOCALAPPDATA\ClaudeTaskbar\widget.log" -Tail 2
```
Atteso: `config loaded from … refresh Ns`, **senza** `(with error)`. Se compare `config error: …`, correggi la riga indicata.

## Aggiornare

```powershell
Set-Location <cartella del progetto>
git pull
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```

## Disinstallare

```powershell
& "$env:LOCALAPPDATA\Programs\ClaudeTaskbar\ClaudeTaskbar.exe" --exit
schtasks /delete /tn ClaudeTaskbar /f
# voci delle versioni precedenti (avvio dalla chiave Run), se presenti:
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name ClaudeTaskbar -ErrorAction SilentlyContinue
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name ClaudeTaskbar -ErrorAction SilentlyContinue
Remove-Item "$env:LOCALAPPDATA\Programs\ClaudeTaskbar", "$env:LOCALAPPDATA\ClaudeTaskbar" -Recurse -Force
```
Chiedi conferma prima dell'ultimo comando: cancella anche l'accesso del widget (`auth\`).

## Risoluzione dei problemi

| Sintomo | Causa probabile | Cosa fare |
|---|---|---|
| `install.ps1` non parte ("esecuzione di script disabilitata") | Criteri di esecuzione di PowerShell | Usa `-ExecutionPolicy Bypass` come nei comandi sopra. |
| `dotnet` non trovato, o errore `NETSDK1045` | Manca il .NET 10 SDK o è vecchio | Chiedi all'utente di installarlo (passo 1). |
| Il widget non si vede | Schermo bloccato, app a schermo intero o processo non avviato | Controlla `LogonUI`, `Get-Process ClaudeTaskbar` e il log. |
| Non parte all'avvio di Windows | Attività `ClaudeTaskbar` mancante o disattivata (dal menu o dall'Utilità di pianificazione) | Controlla con `schtasks /query /tn ClaudeTaskbar`. Se manca, rieseguire `install.ps1` la ricrea; se l'utente l'ha disattivata, chiedi prima di riattivarla. Nel log cerca `autostart setup failed`. |
| Le barre mostrano "–" | Accesso non fatto | Passo 5. |
| "–" anche dopo l'accesso riuscito | Piano senza Claude Code (gratuito) o senza quel limite | Non si risolve lato widget: vedi la tabella dei piani al passo 1. |
| Nel log `usage: HTTP 429` | Il server limita le letture ogni 60 s | Normale: il widget aspetta e riprova. Per evitarlo, `aggiornamentoSecondi: 120`. |
| `usage refresh failed: accesso scaduto…` | Token revocato o scaduto | L'utente ripete l'accesso dal menu. |
| Claude visibile su tutti i desktop virtuali | Opzione «Claude accanto al widget» attiva e widget chiuso in modo anomalo | Riavvia il widget, oppure chiudilo con `--exit`. |
| Il pulsante di Claude manca anche al centro | Widget terminato con la forza mentre l'opzione era attiva | Avvia e poi chiudi il widget con `--exit`, oppure riavvia Claude. |

## Riferimenti rapidi

| Cosa | Dove |
|---|---|
| Programma installato | `%LOCALAPPDATA%\Programs\ClaudeTaskbar\ClaudeTaskbar.exe` |
| Configurazione | `<progetto>\config.jsonc` (percorso salvato in `config-path.txt`) |
| Log | `%LOCALAPPDATA%\ClaudeTaskbar\widget.log` |
| Ultimi limiti letti | `%LOCALAPPDATA%\ClaudeTaskbar\last-usage.json` |
| Chiusura pulita | `ClaudeTaskbar.exe --exit` |
| Anteprima grafica senza schermo | `ClaudeTaskbar.exe --preview out.png sfondo-barra.png <x>` |
