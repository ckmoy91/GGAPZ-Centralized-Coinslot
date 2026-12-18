# Pisonet Accounts + Vouchers (API integration)

A LAN-based account/voucher system for coin-operated pisonet PCs, built to talk to
your existing custom timer software through a small local HTTP endpoint.

- **Server** (`Pisonet.Server.exe`) — accounts, balances, sessions, vouchers, reports.
  Single process. MySQL/MariaDB (XAMPP) is the only storage.
- **Agent** (`Pisonet.Agent.exe`) — full-screen kiosk on each client PC. The account
  panel offers **Login · INSERT COIN · Log out**, and the agent tells your timer to
  add time. Each PC pairs itself by its network card's **MAC address**.
- **TimerStub** (`Pisonet.TimerStub.exe`) — a simulation of the `/addtime` endpoint,
  and the reference contract for wiring the real timer.
- **StatusBoard** (`Pisonet.StatusBoard.exe`) — the counter board where staff log
  customers in, take coins, and start play on a PC.

Language: **C# / .NET Framework 4.8** (preinstalled on Windows 10/11). No NuGet, no
runtime download, no IIS. Compiles with the in-box `csc.exe`.

---

## What's new (1.0.8 → 1.0.14)

- **1.0.8 — `+ COIN` / INSERT COIN is refused when it should be.** Pressing INSERT
  COIN while a session is running, while the coin slot is already waiting for this
  customer, or while somebody else is signed in at the counter / holding the coin
  slot now shows the reason on the agent panel instead of doing nothing or stealing
  the other customer's window.
- **1.0.8 — the counter board START cannot steal an account (1.0.7 rule).** If a PC
  already has an account on its panel, starting a different customer there is
  refused with **PC IN USE** and the reason ("That PC is signed in as Testes. Log
  that account out first."). No minutes are deducted when it is refused.
- **1.0.9 — PCs are identified by MAC address** instead of by a per-PC token. The
  admin page's PCs tab shows each PC's MAC; a renamed machine still knows which PC
  it is.
- **1.0.9 — new storage layout.** Coins, sessions and time balances live in proper
  tables (`coin_events`, `sessions`, `ledger`, `customers`, `pcs`, `vouchers`) with
  reporting views for daily sales and coin reports.
- **1.0.10 — connection-loss cutoff.** If a kiosk loses the server during paid
  time, the bar shows a **NO SERVER** countdown and a toast warns the customer;
  after 4 failed polls (about 8 seconds) the session is cut off, parked and
  refunded automatically when the server comes back. The server also notices PCs
  that stopped talking (offline after 10 s, stale sessions swept after 45 s).
- **1.0.11 — one account row on the panel:** `Login · INSERT COIN · Log out`.
- **1.0.12 — coin-slot reader rewritten.** Pulses are counted when the pulse
  **starts** (not on every edge), the reader measures pulse widths and adapts
  itself to short or long pulses, and it rejects a doubled pulse so nobody gets
  free time. The Coins tab has a new **What the slot is reading** panel (see
  section 8).
- **1.0.14 — rebuild of the shipped installer** from the current source, with all
  of the above included.

---

## 1. Build

```powershell
cd <this folder>
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Output lands in `bin\`:

```
bin\Pisonet.Server.exe
bin\Pisonet.Agent.exe
bin\Pisonet.TimerStub.exe
bin\admin.html
```

If you have Visual Studio, you can also drop the `src` folders into a solution, but
the script is the supported path.

---

## 2. Run the server

On the owner/cashier PC:

```powershell
.\bin\Pisonet.Server.exe --port 8080
```

It prints something like:

```
Storage    : MySQL / MariaDB  (C:\...\bin\db.config)
Listening  : http://+:8080/
Admin page : http://localhost:8080/
```

On first start the server **generates** the admin token and saves it to
MySQL (`config.admin_token`). It is not printed, and the admin page does not
ask for it — the page is served with the token embedded and logs in
automatically.

To inspect or change it:

```sql
SELECT admin_token FROM config WHERE id = 1;
UPDATE config SET admin_token = 'your-own-secret' WHERE id = 1;
```

Restart the server after changing it.

**First run needs a URL reservation** (once, as Administrator), because Windows
restricts `http://+:port/` bindings:

```powershell
netsh http add urlacl url=http://+:8080/ user=%USERNAME%
netsh advfirewall firewall add rule name="Pisonet Server" dir=in action=allow protocol=TCP localport=8080
```

Then the server can run as a normal user. If you skip this, it will tell you and exit.

Open `http://localhost:8080/` — no token prompt; the page is already authorized.

All data lives in MySQL (`pisonet` database). Back it up with phpMyAdmin
→ Export, or `mysqldump` (see `SETUP-MYSQL.md`).

### Using MySQL / MariaDB (XAMPP) instead

See **`SETUP-MYSQL.md`** for the full walkthrough. In short:

1. Install XAMPP, start Apache + MySQL.
2. Import `db/schema.sql` in phpMyAdmin.
3. Install the MariaDB ODBC driver.
4. Edit `bin\db.config` (Driver / User / Password).
5. Start the server. It prints `Storage : MySQL / MariaDB`.

You get real tables (`customers`, `sessions`, `ledger`, `vouchers`, `coin_events`,
`pcs`, `config`) and the reporting views `v_daily_sales`, `v_pc_daily`,
`v_customer_activity`, `v_customer_accounts` and `v_voucher_batches` for
phpMyAdmin.



---

## 3. Add your PCs (as many as you want)

PCs **pair themselves by MAC address**. On the admin page → **PCs**:

- Type `PC-01` → **Add PC** to create an empty waiting slot. The first kiosk that
  connects with no matching MAC adopts it (if it is still empty), or
- Just start the agent on a new PC: it is recognised by its network card and
  appears as `PC-01`, `PC-02`, … automatically.

The PCs tab shows `ID | Name | MAC (pairs the PC) | Status | Last seen`. You can
type or change a MAC with **Set MAC** if you want to bind a specific card to a
specific PC name. There is no token to copy or rotate any more; delete a PC when
it is retired.

---

## 4. Configure and run an agent

Copy `bin\Pisonet.Agent.exe` to a client PC. On first run (when it cannot read its
MAC address) it shows the admin setup dialog; otherwise right-click/ADMIN or
**Ctrl+Shift+A** opens the agent admin menu, where the PC's MAC is shown read-only
for pairing. Edit `agent.json` next to the exe if you prefer:

```json
{
  "ServerUrl": "http://192.168.1.10:8080",
  "PcName": "PC-01",
  "TimerUrl": "http://127.0.0.1:9000/addtime",
  "TimerToken": "timer-secret",
  "FullScreen": true
}
```

Run it again. The kiosk shows the account panel with **Login · INSERT COIN · Log
out**.

- **Ctrl+Shift+Q** closes the agent (for you; customers won't find it).
- Alt+F4 is swallowed.
- To start the agent automatically at login, put a shortcut in
  `shell:startup`, or use Task Scheduler with "At log on".

`ServerUrl` must be reachable from the client: use the server PC's LAN IP, not
`localhost`. Make the server PC's IP static/reserved in your router.

---

## 5. Wire your custom timer software

The agent calls one endpoint after the server approves a session:

```
POST http://127.0.0.1:9000/addtime
X-Timer-Token: timer-secret
Content-Type: application/json

{ "seconds": 1200, "ref": "s_ab12cd34ef56" }
```

Rules the real timer must follow:

1. **Verify `X-Timer-Token`** and reject mismatches.
2. **Idempotency:** if `ref` was already applied, do *not* add time again. Return
   `{"ok":true,"duplicate":true}`. This makes agent retries safe.
3. **Add `seconds`** to the current session's remaining time (or start one).
4. Return JSON with `ok: true`.

`Pisonet.TimerStub.exe` is a working implementation of exactly that, using a
`HashSet` of `ref` values. Run it while testing the agent:

```powershell
.\bin\Pisonet.TimerStub.exe --port 9000 --token timer-secret
```

For your real software it is usually ~20 lines: parse the body, check the token,
dedupe on `ref`, and call the **same `AddSeconds()` function your coin acceptor
already calls**. You are only giving that function a second input path.

> Do **not** integrate by writing into the timer's database. See the API-vs-DB
> discussion: schema coupling, RAM-cached state, and duplicate credits all make the
> DB path fragile. The endpoint is the contract.

---

## 6. Accounts and vouchers

- **Create account:** Admin → Customers → username + PIN (+ optional starting minutes).
- **Top up:** Customers → *Top up* → minutes + cash received (centavos).
  Example: 60 minutes, 1500 centavos = P15.
- **Vouchers:** Vouchers → set count / minutes / peso value / valid days → *Generate*.
  Copy the codes to print. Codes are redeemed from the admin panel — the PCs have
  no redeem box any more; a PC's account panel offers **INSERT COIN** instead.
- **Rate:** Settings → *centavos per minute*. Default 25 = **P1.00 = 4 minutes**.
  Changing the rate does **not** change minutes already on an account.

A voucher is a prepaid block of minutes, sold for cash. Because it grants minutes
(not pesos), a later rate change doesn't silently reprice old vouchers.

### Inserting coins from the PC

The coin acceptor lives at the counter, so that is where money is added:

1. The customer already has an account on a PC (the counter put them there).
2. They press **INSERT COIN** on that PC. The server signs them in on the counter
   board for a short window (Coins tab → *PC INSERT COIN window*, default **30 s**)
   and holds the coin slot for them.
3. They drop coins. Every drop lands on that PC's account, and the balance on the
   panel updates by itself while they are still standing there.
4. The window closes, the board goes back to its login screen, and the customer
   presses **START** on the PC.

The window is a plain countdown from the button press. **A coin restarts it**; a
click, a key or a mouse move does not, so nobody can keep the coin slot open by
poking the screen.

The counter refuses the request while a different account is signed in there
("ckmoy is signed in at the counter"), and while the coin slot is already waiting
for another customer ("The coin slot is in use by ... Please wait a moment."), so
two customers' money never mixes. Pressing **INSERT COIN** while a session is
running, or while your insert window is already open, shows the reason on the
panel instead of silently doing nothing. The counter login itself is a heartbeat:
if the board is closed, the login expires in about 15 seconds instead of blocking
every PC forever.

### Logging the panel out on its own

When a session ends the customer lands back on the account panel with their
remaining time. After a while the kiosk logs that account out by itself — the next
customer must not find a stranger's name, balance and START button waiting. The
timeout is **Clients tab → Account panel logoff (seconds)**, default **120**
(2 minutes), `0` = never log out on its own.

The last 20 seconds are shown as *"Logging out in 14s"*. It is a plain timer: the
same wait for everybody. Clicks, keys and mouse movement deliberately do **not**
restart it, so leaving a hand on the mouse cannot keep somebody's balance on
screen. The counter board behaves the same way and shows the last seconds in a red
**SIGN OFF 12s** chip next to the customer's name.

---

## 7. How a session settles

1. Agent → `POST /api/agent/start` with username, PIN, minutes.
2. Server checks the PIN and balance, **deducts the minutes up front**, opens a
   session, writes a ledger row. Prepaid = crash-safe.
3. Agent tells the timer to add the time.
4. If the timer rejects the request, the agent calls `/end?failed` and the server
   **refunds the full amount** — nobody is charged for time they didn't get.
5. Agent heartbeats every 60 s. On timeout/end it reports elapsed seconds.

**Refunds:** by default, unused minutes are *not* refunded (matches coin behavior).
Turn on *Refund unused minutes* in Settings for pro-rated early logout.

**Crash/offline (1.0.10):** if a client loses the server mid-session, the floating
bar changes to **NO SERVER 6s** (counting down) and a toast warns the customer. If
the server is still unreachable after 4 failed 2-second polls (about 8 seconds)
the session is cut off, the kiosk returns to the account panel, and the unfinished
session is parked; when the server is reachable again it is settled with a
refund. The server marks a PC offline after 10 seconds of silence and sweeps
sessions whose kiosk has been silent for more than 45 seconds (with refund).

**START cannot steal an account:** the counter board refuses to start a different
customer on a PC that already has an account on its panel (**PC IN USE** — "That
PC is signed in as Testes. Log that account out first."). No minutes are deducted
for a refused start. The kiosk's **START** always plays the account the counter
put on that PC.

---

## 8. Coin acceptor (hardware)

### How the slot should be wired

- The acceptor's **COIN / pulse output** goes to **CTS** of the RS232 DB9 adapter
  (FTDI USB–serial), and the acceptor's **GND** goes to the adapter's **GND** (DB9
  pin 5, or the adapter's ground pin). The acceptor uses its own power supply.
- The server holds the RTS line high (pin 7, 10k pull-up rail), so the line sits
  **idle HIGH** and each pulse pulls it **LOW** for its width. The reader learns
  the idle level when the port opens, so inverted wiring also counts, but the
  standard setup is idle high / pulse low.
- Program the acceptor so pulses match money: **P1 = 1, P5 = 5, P10 = 10 pulses**.
  In the admin page → **Coins** tab set **1 pulse = 100 centavos** (₱1 per pulse)
  unless your acceptor is programmed differently.
- Set the COM port to the one Windows gives the USB adapter (Device Manager →
  Ports), tick **Coin slot enabled**, and press **Save**. The page reports
  `open on COMx` or the exact error if the port cannot be opened.
- Pulses are grouped into drops: after the line has been quiet for **0.7 s**, the
  drop is banked as one row (pulses × 1 pulse value), so a ₱5 coin is one row with
  5 pulses. A coin dropped while nobody has the slot armed is kept in the
  **Unclaimed** pool — nothing is ever thrown away.

### The coin reader (1.0.12)

- **Counts pulse starts.** A pulse is counted when the line leaves its idle level
  (the start of the pulse), not when it returns. One pulse = one count, even when
  the pulse runs straight into the next coin's gap.
- **Self-correction.** The reader measures each pulse width and the gaps between
  pulses, and adapts its debounce window to what the slot actually sends. Short
  pulses (a few ms) and long pulses both count without changing settings.
- **Doubled-pulse guard.** If one coin produces two pulse starts far too close
  together (relative to the learned start-to-start period), the second is rejected
  as a doubled pulse / bounce, so nobody gets free time and the shop does not lose
  money.
- **Chatter ignored.** A line change that vanishes before the debounce ends is
  counted as ignored chatter, not as a pulse.

### Reading the "What the slot is reading" panel

Admin → **Coins** → the card under the settings shows, in plain words, what the
server sees on the acceptor line:

| Line on the panel | What it means |
|---|---|
| **Line: idle (line sitting HIGH/LOW)** | Port is open and no pulse is arriving. |
| **Line: PULSE arriving (line HIGH/LOW)** | The line is currently away from idle — a pulse is in progress. |
| **Last drop** | When the last drop was banked, how many pulses it had, its peso value, and whether it came **from the slot** or was a **simulated test** (simulated drops never count as money). |
| **Last pulse width** | Width of the most recent pulse in milliseconds. |
| **Typical pulse / Typical gap / Start to start** | What the reader has learned from real pulses so far ("learning" until enough pulses arrive). |
| **Pulses counted / Drops counted** | Hardware pulses and coin drops seen since the server started. |
| **Chatter ignored** | Brief level changes that were filtered out as noise. |
| **Doubled pulses rejected** | Pulse starts rejected by the doubled-pulse guard. |
| **Reader settings in use** | The debounce and doubled-pulse cutoff currently applied — they adapt automatically. |

The line under the numbers gives the verdict in plain words:

- **Coin slot is switched off** — enable it in the settings and Save.
- **Cannot open COMn** — the server cannot see an acceptor on that port; check the
  USB adapter, the COM port number and the cable.
- **No pulses have reached the server yet** — the port is open but the line has
  not moved. Drop a real coin; if P1/P5/P10 work but this still says zero, those
  were simulated — the real acceptor is not reaching the server (wiring, port or
  acceptor programming).
- **The slot is sending pulses** — hardware is reaching the server; the numbers
  tell you the pulse width and gap it is sending.

The **P1 / P5 / P10** test buttons feed the same money path as real coins
(`/coins/simulate`), so the whole credit flow can be verified without the
acceptor installed; they show up in **Last drop** as *simulated test - never
money* and do not add to **Pulses counted**.

---

## 9. Security notes

- PINs are PBKDF2 (100k iterations, per-user salt). 5 bad attempts → 60 s lockout.
- Each PC is identified by its network card's **MAC address** (sent as `X-Pc-Mac`),
  not by a per-PC token; an already-paired PC that still sends an old token is
  still accepted. MAC addresses can be spoofed on the local network, so keep the
  server on the shop LAN (or behind Tailscale) as before.
- Admin token is separate; keep it off the client PCs.
- Bind to the LAN only. If you ever expose the server to the internet, put TLS in
  front of it — this build speaks plain HTTP.
- Kiosk lockdown is best-effort. A customer with local Administrator can still fake
  local time. The defense is that **balances live on the server and are deducted
  there**, so faking local time never creates balance. Heartbeats also let you spot a
  PC whose session ran longer than it paid for.
- Keep the coin acceptor working as a fallback. Accounts are additive.

---

## 10. File layout

```
build.ps1
src/Server/     Program.cs  Api.cs  Store.cs  IStore.cs  MySqlStore.cs  Models.cs
                Secrets.cs  CoinSlot.cs  PulseTracker.cs  admin.html
src/Agent/      Program.cs  KioskForm.cs  AdminForm.cs  Config.cs  Http.cs
                Prompt.cs  Machine.cs  Theme.cs  Sound.cs  Startup.cs  ...
src/TimerStub/  Program.cs
src/Watchdog/   Program.cs

db/schema.sql        MySQL tables + reporting views
SETUP-MYSQL.md       XAMPP / ODBC walkthrough
db.config.example    copy to bin\db.config
installer/           Pisonet.iss, Compile.ps1 and overrides (installer build)
```

## 11. Adding clients later

1. On the new PC, install the client (or copy `Pisonet.Agent.exe` and its files) and
   open the agent admin menu (**Ctrl+Shift+A**) to set `ServerUrl`, `PcName` and
   the timer settings. The PC's MAC is shown read-only there.
2. Run the agent. It pairs itself by MAC: it adopts an empty waiting slot created
   with **Add PC**, or appears as a new `PC-xx` row automatically.
3. If you need a specific PC name on a specific machine, use **Set MAC** on the
   admin PCs tab (or **Edit** the name) instead of waiting for auto-pairing.

No restart of the server, no rebuild, no per-client licensing logic. The admin page
shows each PC as **online** if it has talked to the server in the last 10 seconds,
and lists its MAC address and last seen time.

---

## 12. Remote access from another network (Tailscale)

The server listens on `http://+:8080/`, which is reachable on your LAN only. To open
the admin page from a phone or laptop on a **different network**, use Tailscale. It
is free for personal use, needs no router changes, and encrypts the connection.

### On the server PC

1. Install Tailscale from <https://tailscale.com/download> and sign in.
2. Start `Pisonet.Server.exe` as usual.
3. Open the Tailscale tray icon and note the `100.x.x.x` address.

### On the phone or laptop

1. Install Tailscale and sign in with the **same account**.
2. Open `http://100.x.x.x:8080/` in the browser.
3. Log in with the web admin account.

### If the page does not load

- Make sure both devices show **Connected** in Tailscale.
- Allow the port in Windows Firewall (run as Administrator):

```powershell
netsh advfirewall firewall add rule name="Pisonet Server" dir=in action=allow protocol=TCP localport=8080
```

- Keep the server PC awake and `Pisonet.Server.exe` running.
- On the same Wi-Fi you can also use `http://<server-LAN-IP>:8080/` (find it with `ipconfig`).

### Security

- Tailscale encrypts traffic; do **not** forward port 8080 on your router.
- Use a long, unique admin password.
- Never expose MySQL port 3306.
- The admin page speaks plain HTTP inside the tailnet; keep Tailscale running on both ends.

### Alternatives

- **Cloudflare Tunnel**: `cloudflared tunnel --url http://localhost:8080` prints a
  temporary HTTPS URL. Convenient, but it goes through a third party.
- **Router port forwarding + DDNS**: works, but it is plain HTTP and bots will find it.
  Not recommended without TLS in front.
