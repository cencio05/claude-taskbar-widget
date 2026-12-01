# Guida utente

Questa guida spiega cosa fa il widget, le opzioni che puoi scegliere, i **compromessi** che ognuna comporta e come funziona il file di configurazione `config.jsonc`.

- [Cosa vedi sulla barra](#cosa-vedi-sulla-barra)
- [Piani Claude supportati](#piani-claude-supportati)
- [Primo avvio: l'accesso per leggere i limiti](#primo-avvio-laccesso-per-leggere-i-limiti)
- [Il menu (tasto destro)](#il-menu-tasto-destro)
- [Opzioni e compromessi](#opzioni-e-compromessi)
- [Comportamenti automatici](#comportamenti-automatici)
- [Il file di configurazione `config.jsonc`](#il-file-di-configurazione-configjsonc)
- [Dove salva i dati](#dove-salva-i-dati)
- [Disinstallazione](#disinstallazione)
- [Problemi noti](#problemi-noti)

---

## Cosa vedi sulla barra

![Barra con Claude al centro e il widget a destra](img/barra-predefinita.png)

Il widget è una piccola striscia agganciata alla barra delle applicazioni, subito a sinistra dell'area di notifica (Wi-Fi, volume, orologio). Mostra due barre:

| Riga | Significato | Si azzera |
|---|---|---|
| **S** | limite della **sessione** (finestra di 5 ore) | 5 ore dopo l'inizio della sessione |
| **W** | limite **settimanale** (*week*) | una volta a settimana |

A destra di ogni barra c'è la percentuale già usata. Il colore cambia con l'utilizzo:

![Stati del widget: colori, passaggio del mouse, ordine invertito](img/anteprima-stati.png)

*Dall'alto: utilizzo basso (blu), alto (giallo/rosso) con il mouse sopra, ordine dei pulsanti invertito. Il pulsante di Claude accanto al widget compare solo con l'opzione [«Claude accanto al widget»](#1-claude-al-centro-o-accanto-al-widget).*

- **Blu**: sotto il 70%
- **Giallo**: dal 70%
- **Rosso**: dal 90%

Soglie e colori si cambiano nel [file di configurazione](#il-file-di-configurazione-configjsonc).

**Passando il mouse** sopra le barre compare il dettaglio, con l'orario di azzeramento di ogni limite:

![Suggerimento con i dettagli dei limiti](img/tooltip.png)

**Un clic** sulle barre forza una lettura immediata dei limiti.

---

## Piani Claude supportati

> 💳 **Le barre dei limiti richiedono un abbonamento Claude a pagamento che includa Claude Code (Pro o superiore).** Con il piano gratuito non funzionano.

Il widget non legge i limiti dall'app desktop: usa lo **stesso accesso di Claude Code** (`claude auth login`) e lo stesso indirizzo che Claude Code usa per i propri limiti. Quindi funziona solo con un account per cui Claude Code è disponibile.

| Piano | Barre dei limiti | Dettagli |
|---|---|---|
| **Gratuito** | ❌ No | Claude Code non è incluso nel piano gratuito: l'accesso dal menu non va a buon fine e le barre restano su «–». |
| **Pro** | ✅ Sì | È il piano su cui il widget è stato provato. |
| **Max / Ultra** | ✅ Dovrebbe | Stesso accesso e stessi dati (finestra di 5 ore e settimanale). Le percentuali sono relative ai limiti del tuo piano. Non provato. |
| **Team / Enterprise** | ⚠️ Probabilmente | Claude Code è incluso nei posti Team ed Enterprise; sui vecchi piani Enterprise serve un posto che lo includa. All'accesso scegli il piano dell'organizzazione e autorizzalo. Se il piano non ha la finestra di 5 ore o quella settimanale, il server non manda quel dato e la barra mostra «–». Non provato. |
| **Solo chiave API** | ❌ No | Il widget usa l'abbonamento, non le chiavi API; l'uso via API non ha questi limiti. |

Il **pulsante dell'app Claude** (aprire, portare in primo piano, spostarlo accanto al widget) funziona con **qualsiasi** piano, anche gratuito: non usa l'accesso.

Fonti: [Use Claude Code with your Pro or Max plan](https://support.claude.com/en/articles/11145838-use-claude-code-with-your-pro-or-max-plan.md), [Claude Code user FAQ](https://support.claude.com/en/articles/11845131-what-is-the-claude-code-user-faq).

---

## Primo avvio: l'accesso per leggere i limiti

L'app desktop di Claude non rende disponibili i limiti ad altri programmi. Per questo il widget usa **un proprio accesso** al tuo account, separato dall'app:

1. Clic destro sul widget → **«Accedi per leggere i limiti…»**.
2. Si apre una finestra del terminale con Claude Code (`claude auth login`) e poi il browser: accedi con il tuo account Claude.
3. Entro pochi secondi le barre mostrano le percentuali.

Le credenziali restano sul tuo PC in `%LOCALAPPDATA%\ClaudeTaskbar\auth\`, separate da quelle dell'app desktop. Il widget le rinnova da solo quando scadono.

> ⚠️ Il widget legge i limiti da un indirizzo **non documentato ufficialmente** (lo stesso usato da Claude Code). Se Anthropic lo cambia, il widget potrebbe smettere di mostrare i dati.

---

## Il menu (tasto destro)

![Menu del widget](img/menu.png)

| Voce | Cosa fa |
|---|---|
| **Apri Claude** | Apre Claude o lo porta in primo piano. |
| **Aggiorna i limiti ora** | Legge subito i limiti, come un clic sulle barre. |
| **Apri la pagina «Utilizzo» su claude.ai** | Apre nel browser la pagina ufficiale dei limiti. |
| **Accedi per leggere i limiti…** / **Ripeti l'accesso…** | Avvia (o ripete) l'accesso descritto sopra. |
| **Disconnetti il widget dall'account** | Cancella l'accesso del widget (non tocca l'app Claude). |
| **Sposta Claude qui, accanto al widget** / **Riporta Claude al centro della barra** | Il nome cambia in base allo stato attuale: vedi [opzione 1](#1-claude-al-centro-o-accanto-al-widget). |
| **Avvia con Windows** | Attiva o disattiva l'avvio automatico del widget. |
| **Modifica colori e aggiornamento (config.jsonc)…** | Apre il [file di configurazione](#il-file-di-configurazione-configjsonc) nel Blocco note. |
| **Chiudi il widget** | Chiude il widget e rimette tutto come prima, compreso il pulsante di Claude al centro. |

---

## Opzioni e compromessi

### 1. Claude al centro o accanto al widget

È l'unica scelta con compromessi importanti.

#### Claude al centro (predefinito)

![Claude al centro, widget a destra](img/barra-predefinita.png)

Claude ha il suo normale pulsante tra le altre app, gestito da Windows. A destra c'è solo il widget dei limiti.

- ✅ Nessun effetto collaterale: desktop virtuali, Visualizzazione attività (Win+Tab) e anteprime funzionano come per qualsiasi app.
- ➖ Claude non sta accanto al widget.

#### Claude accanto al widget (opzionale)

![Claude accanto al widget](img/barra-claude-accanto.png)

Il pulsante di Claude si sposta nella striscia, accanto al widget, e sparisce dal centro della barra. Se hai **fissato Claude alla barra**, però, al centro resta la sua icona fissata (senza la lineetta sotto): vedi la tabella più in basso. Il pulsante imita quelli di Windows 11:
- un clic apre Claude, lo porta in primo piano o lo riduce a icona;
- la lineetta sotto l'icona indica se Claude è aperto (grigia) o attivo (colore d'accento);
- puoi **trascinare** il pulsante di Claude e il widget per scambiarli di posto.

**Il compromesso: i desktop virtuali.** Windows non permette di togliere il pulsante di una finestra dalla barra senza che quella finestra smetta di appartenere a un desktop virtuale. A quel punto Windows la mostrerebbe su **tutti** i desktop. Il widget quindi **simula** i desktop virtuali per Claude:

- si ricorda su quale desktop sta Claude (la sua "casa");
- quando passi a un altro desktop, nasconde la finestra di Claude (in circa 30 ms);
- quando torni sul desktop di Claude, la rimostra (in circa 15 ms);
- per **spostare** Claude su un altro desktop, vai su quel desktop e clicca il pulsante di Claude (o «Apri Claude»). Anche aprire Claude dal menu Start su un altro desktop lo sposta lì.

Effetti collaterali di questa simulazione:

| Effetto | Dettaglio |
|---|---|
| Animazione diversa nel cambio desktop | Claude non "scorre" con il suo desktop: sparisce di colpo all'inizio dell'animazione e ricompare di colpo quando torni. |
| Niente trascinamento in Win+Tab | Non puoi spostare Claude trascinandolo nella Visualizzazione attività: si sposta con un clic sul suo pulsante, dal desktop di destinazione. |
| Su un altro desktop il pulsante sembra "chiuso" | È normale: Claude è aperto, ma su un altro desktop. Cliccandolo lo porti lì. |
| Claude fissato alla barra: l'icona resta anche al centro | Il widget toglie dal centro il pulsante della **finestra**, non il collegamento fissato. Se vuoi Claude solo accanto al widget, al centro fai clic destro sull'icona → **«Rimuovi dalla barra delle applicazioni»**. |
| Se il widget si chiude in modo anomalo | Claude può restare nascosto finché non lo riapri (dal menu Start o riavviando il widget, che lo ritrova). Con «Chiudi il widget» tutto torna normale. |
| Finestra nascosta "dall'esterno" | Claude vede la sua finestra nascosta come se l'avessi chiusa nell'area di notifica: in teoria potrebbe cambiare il modo in cui mostra le notifiche. |

Per tornare alla situazione normale: menu → **«Riporta Claude al centro della barra»**.

### 2. Frequenza di aggiornamento dei limiti

Il widget legge i limiti ogni **60 secondi**; la frequenza si cambia in [`config.jsonc`](#il-file-di-configurazione-configjsonc).

| Intervallo | Pro | Contro |
|---|---|---|
| **60 s** (predefinito) | Dati sempre freschi | Il server ogni tanto rifiuta una lettura (HTTP 429, "troppe richieste"). Il widget aspetta il tempo indicato dal server e intanto mostra l'ultimo dato, senza avvisi se ha meno di 5 minuti. |
| **120 s** o più | Nessun rifiuto dal server | Dati aggiornati meno spesso |

Dopo un errore vero (per esempio senza connessione) il widget riprova raddoppiando l'attesa ogni volta, fino al massimo impostato in `riprovaDopoErroreMaxMinuti`.

### 3. Avvio con Windows

Attivo di default. Si attiva o disattiva dal menu con **«Avvia con Windows»**.

Dietro le quinte è un'**attività pianificata** di Windows, `ClaudeTaskbar` (Utilità di pianificazione → Libreria), che avvia il widget pochi secondi dopo il tuo accesso. Gira con il tuo utente, senza privilegi di amministratore, senza limite di durata e anche a batteria. Puoi anche disattivarla dall'Utilità di pianificazione: la spunta nel menu lo rispecchia. Il widget **non** compare in Impostazioni → App → Avvio.

> **Perché non la chiave `Run` del registro?** Le prime versioni usavano `HKCU\…\CurrentVersion\Run`, con l'approvazione in `…\Explorer\StartupApproved\Run`. Su almeno un PC Windows 11 Explorer saltava quella voce a ogni accesso, senza errori, mentre avviava le altre. L'attività pianificata non dipende da Explorer. `install.ps1` e la voce del menu cancellano le vecchie voci `Run`.

### 4. Ordine dei pulsanti

Disponibile solo con l'opzione «Claude accanto al widget»: trascina un pulsante sopra l'altro per scambiarli. L'ordine viene ricordato.

---

## Comportamenti automatici

| Situazione | Cosa fa il widget |
|---|---|
| App a schermo intero (giochi, video) | Si nasconde insieme alla barra e ricompare da solo quando la barra torna. |
| Screenshot (Win+Shift+S) | Non si nasconde: lo strumento di cattura è riconosciuto e ignorato. |
| Tema chiaro/scuro di Windows | Colori di testo e sfondi si adattano automaticamente. |
| Ridimensionamento schermo / DPI | Si ridimensiona in base alla scala della barra. |
| Riavvio di Esplora risorse | Si ricrea da solo sulla nuova barra. |
| Claude chiede attenzione | Con Claude accanto al widget, il suo pulsante si colora come quelli di Windows. |

---

## Il file di configurazione `config.jsonc`

Si trova nella cartella del progetto, e si apre anche dal menu con **«Modifica colori e aggiornamento (config.jsonc)…»**.

- È un file JSON con commenti: le righe che iniziano con `//` vengono ignorate.
- **Le modifiche si applicano da sole** entro un paio di secondi dal salvataggio, senza riavviare nulla.
- Se il file contiene un errore, il widget **continua con i valori precedenti** e mostra l'errore nel suggerimento sopra le barre, con il numero di riga.

### Le impostazioni

| Chiave | Valore predefinito | Significato |
|---|---|---|
| `aggiornamentoSecondi` | `60` | Ogni quanti secondi leggere i limiti (minimo 30, massimo 3600). |
| `riprovaDopoErroreMaxMinuti` | `15` | Attesa massima tra i tentativi dopo un errore. |
| `colori.normale` | `"#257DE0"` | Colore sotto la soglia di attenzione. |
| `colori.attenzione` | `"#E8A33D"` | Colore dalla soglia di attenzione. |
| `colori.critico` | `"#E8484D"` | Colore dalla soglia critica. |
| `colori.sfondoBarra` | `null` | Colore della parte vuota della barra; `null` = automatico (segue il tema chiaro/scuro). |
| `soglie.attenzione` | `70` | Percentuale da cui la barra diventa "attenzione". |
| `soglie.critico` | `90` | Percentuale da cui la barra diventa "critico" (non può essere minore di quella di attenzione). |

I colori si scrivono in esadecimale `"#RRGGBB"` (per esempio `"#257DE0"`); funzionano anche i nomi inglesi come `"red"`.

### Esempio

Barre verdi sotto il 70% e aggiornamento ogni 2 minuti:

```jsonc
{
  "aggiornamentoSecondi": 120,
  "riprovaDopoErroreMaxMinuti": 15,
  "colori": {
    "normale": "#22AA44",
    "attenzione": "#E8A33D",
    "critico": "#E8484D",
    "sfondoBarra": null
  },
  "soglie": { "attenzione": 70, "critico": 90 }
}
```

Risultato:

![Barre con il colore personalizzato](img/colori-personalizzati.png)

### Da dove viene letto

1. Il file `config.jsonc` **nella cartella del progetto**: `install.ps1` ne scrive il percorso in `config-path.txt`, accanto al programma installato.
2. Se la cartella del progetto viene spostata o cancellata, il widget usa la **copia** `config.jsonc` accanto al programma installato (`%LOCALAPPDATA%\Programs\ClaudeTaskbar\`).
3. Se non trova nessuno dei due, usa i valori predefiniti.

---

## Dove salva i dati

| Percorso | Contenuto |
|---|---|
| `%LOCALAPPDATA%\Programs\ClaudeTaskbar\` | Il programma installato, `config-path.txt` e la copia di riserva di `config.jsonc`. |
| `%LOCALAPPDATA%\ClaudeTaskbar\settings.json` | Stato interno (ordine dei pulsanti, opzione Claude accanto, desktop di Claude). Non va modificato a mano. |
| `%LOCALAPPDATA%\ClaudeTaskbar\last-usage.json` | Ultimi limiti letti, mostrati subito all'avvio. |
| `%LOCALAPPDATA%\ClaudeTaskbar\widget.log` | Diario degli eventi (utile per capire i problemi). |
| `%LOCALAPPDATA%\ClaudeTaskbar\auth\` | L'accesso del widget al tuo account. **Non condividere questa cartella.** |

---

## Disinstallazione

```powershell
& "$env:LOCALAPPDATA\Programs\ClaudeTaskbar\ClaudeTaskbar.exe" --exit
schtasks /delete /tn ClaudeTaskbar /f
# solo se avevi installato una versione precedente (avvio dalla chiave Run):
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name ClaudeTaskbar -ErrorAction SilentlyContinue
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name ClaudeTaskbar -ErrorAction SilentlyContinue
Remove-Item "$env:LOCALAPPDATA\Programs\ClaudeTaskbar", "$env:LOCALAPPDATA\ClaudeTaskbar" -Recurse -Force
```

`--exit` chiude il widget in modo pulito: rimette il pulsante di Claude al centro e rende di nuovo visibile Claude, se era nascosto.

---

## Problemi noti

- **Le barre mostrano "–"**: manca l'accesso (vedi [Primo avvio](#primo-avvio-laccesso-per-leggere-i-limiti)) oppure il server non risponde. Passa il mouse sopra le barre per leggere il motivo.
- **Le barre restano su "–" anche dopo l'accesso**: il tuo piano non include Claude Code (per esempio il piano gratuito), oppure non ha quel limite. Vedi [Piani Claude supportati](#piani-claude-supportati).
- **Barre sbiadite**: i dati sono vecchi perché le ultime letture non sono riuscite. Il motivo è nel suggerimento.
- **Il widget copre parte delle icone centrali**: succede solo con moltissime app aperte. Windows non sa che il widget esiste e non gli lascia spazio.
- **Solo Windows 11 e solo la barra dello schermo principale.**
- **Funziona solo con l'app Claude installata dal pacchetto ufficiale per Windows** (MSIX, `Claude_pzs8sxrjxfjjc`).
