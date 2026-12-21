# Pisonet Accounts + Vouchers

A LAN-based account and voucher system for coin-operated pisonet shops. It keeps customer
balances, coin drops, play sessions, vouchers and sales reports in one place, and connects
to the timer software already running on your PCs.

## What is in the package

| Program | What it does |
|---|---|
| **Pisonet.Server.exe** | The shop server. Handles accounts, balances, sessions, vouchers, coins and reports. It stores everything in MySQL/MariaDB (XAMPP). One server runs for the whole shop. |
| **Pisonet.Agent.exe** | The kiosk on each customer PC. Shows **Login · INSERT COIN · Log out**, signs the customer in, starts the timer, and returns to the login screen when the session ends. |
| **Pisonet.StatusBoard.exe** | The counter screen. Staff log customers in, take coins, pick a PC and press START. |
| **Pisonet.TimerStub.exe** | A test timer. It accepts the same `/addtime` call as your real timer, so you can test the whole flow before wiring the real timer. |
| **admin.html** | The admin page served by the server. Use it for Clients, Accounts, Vouchers, Coins and Sales Report. |

Built with **C# / .NET Framework 4.8**. Windows 10 and 11 already include what is needed.
There is no NuGet package, no installer prerequisite and no IIS. The build script uses the
`csc.exe` that comes with Windows.

---

## What's new

- **3-month coin log - CCTV-style retention.** The coin log keeps the newest **3 calendar months** of drops and deletes the oldest month when a new month starts. It no longer wipes the whole log on the 1st. See [Coin log and sales report](#coin-log-and-sales-report).
- **Sales Report: Time consumed by PC.** The old "By PC" card showed where coins were dropped. It now shows the actual play time consumed on each PC in the selected date range.
- **Sales Report: Last 3 months button.** The range picker now has a **Last 3 months** shortcut to match the new coin log window.
- **Admin Clients list shows the user.** Online clients show the username of the account signed in on that PC instead of just saying "online".
- **Coin-slot reader improvements.** Pulses are counted when each pulse starts, the reader adapts to short and long pulses, and doubled pulses are rejected.
- **Coin drop fixes.** Logging in and inserting a coin at the counter now shows the account name in the success message instead of calling it "unclaimed".
- **Kiosk bar notifications.** Notifications stay outside the session bar and do not cover the customer's timer.
- **StatusBoard layout.** The board adapts to 10 to 50 clients and stays readable on 1440x900, 1366x768 and 1280x720 screens.
- **Older releases (1.0.8 to 1.0.14).**
  - INSERT COIN is refused with a reason when a session is already running, the coin slot is waiting for someone else, or another account is signed in at the counter.
  - The counter START button refuses a different customer on a PC that already has an account signed in (**PC IN USE**).
  - PCs pair by MAC address instead of a copied per-PC token.
  - A lost connection shows **NO SERVER** and cuts the session off instead of letting the customer play free.
  - The shipped installer is rebuilt from the current source.

---

## Quick start

### 1. Build

```powershell
cd <this folder>
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The output goes to `bin\`:

```text
bin\Pisonet.Server.exe
bin\Pisonet.Agent.exe
bin\Pisonet.TimerStub.exe
bin\Pisonet.Watchdog.exe
bin\Pisonet.StatusBoard.exe
bin\admin.html
```

Using Visual Studio is optional. `build.ps1` is the supported build path.

### 2. Prepare MySQL / MariaDB

Follow **[SETUP-MYSQL.md](SETUP-MYSQL.md)**. In short:

1. Install XAMPP and start **MySQL** (and Apache if you want phpMyAdmin).
2. Import `db/schema.sql` in phpMyAdmin.
3. Install the **MariaDB ODBC driver**.
4. Copy `db.config.example` to `bin\db.config` and edit the Driver, User and Password.
5. Start the server. It should print `Storage : MySQL / MariaDB`.

All data is stored in the `pisonet` database. Back it up from phpMyAdmin using **Export**,
or use `mysqldump`.

### 3. Start the server

On the owner or cashier PC:

```powershell
.\bin\Pisonet.Server.exe --port 8080
```

You should see:

```text
Storage    : MySQL / MariaDB  (C:\...\bin\db.config)
Listening  : http://+:8080/
Admin page : http://localhost:8080/
```

The first run needs a one-time URL and firewall reservation. Run these in an **Administrator**
PowerShell:

```powershell
netsh http add urlacl url=http://+:8080/ user=%USERNAME%
netsh advfirewall firewall add rule name="Pisonet Server" dir=in action=allow protocol=TCP localport=8080
```

If you skip this, the server tells you and exits. For a one-PC test, `.\bin\Pisonet.Server.exe --local-only --port 8080`
keeps it on `http://localhost:8080/` without the reservation.

### 4. Open the admin page

Open `http://localhost:8080/` in a browser on the server PC.

- If this is a new server, the page asks you to **create the first admin account**.
- If an admin already exists, log in with the admin username and password.
- The admin login is cleared when the browser tab or window closes. A page refresh keeps you
  signed in.

Use the tabs across the top: **Clients**, **Accounts**, **Vouchers**, **Coins** and **Sales Report**.

### 5. Add the PCs

PCs pair by **MAC address**. In **Clients**:

- Type a name such as `PC-01` and press **Add client** to create an empty waiting slot, or
- Start the agent on a new PC and it appears as `PC-01`, `PC-02`, and so on.

The Clients table shows **ID**, **Name**, **MAC (pairs the PC)**, **Status**, **Last seen** and
the control buttons. An online client shows the username of the account using that PC.
Use **Set MAC** if you want a specific network card bound to a specific PC name. There is no
token to copy or rotate. Delete a PC when it is retired.

### 6. Install the agent on each customer PC

Copy the agent and its support files to each customer PC. On first run, or when the PC's MAC
cannot be read, the agent shows its setup dialog. Press **Ctrl+Shift+A** at any time to open
the agent admin menu, where the PC's MAC is shown read-only for pairing.

The agent reads `agent.json` next to the exe. A simple example:

```json
{
  "ServerUrl": "http://192.168.1.10:8080",
  "PcName": "PC-01",
  "TimerUrl": "http://127.0.0.1:9000/addtime",
  "TimerToken": "timer-secret",
  "FullScreen": true
}
```

`ServerUrl` must be the server PC's LAN address, not `localhost`. Give the server PC a static
IP address or a DHCP reservation in your router.

- **Ctrl+Shift+Q** closes the agent. Customers will not normally find it.
- Alt+F4 is ignored.
- To start the agent automatically at login, put a shortcut in `shell:startup`, or create a
  Task Scheduler task that runs **At log on**.

### 7. Optional: start the test timer

Run the timer stub on the server PC while testing:

```powershell
.\bin\Pisonet.TimerStub.exe --port 9000 --token timer-secret
```

It accepts the same calls as the real timer. When you are ready, point the agent's `TimerUrl`
at your real timer and follow [Wire your timer](#wire-your-timer).

---

## Daily use

### Counter and status board

The status board is the staff screen:

1. Pick the PC the customer will use.
2. Log the customer in with their username and PIN.
3. Insert coins now, if the customer is paying cash.
4. Press **START**.

If a PC already has a different account signed in, the board refuses the start and shows
**PC IN USE** with the reason. No minutes are deducted for a refused start. The kiosk's
START always plays the account that was placed on that PC.

### Customer PC

The customer PC runs the full-screen agent. After the counter logs them in, the panel shows
**Login · INSERT COIN · Log out**:

- Press **START** to begin play.
- Press **INSERT COIN** to pay at the counter coin slot. See [Inserting coins from the PC](#inserting-coins-from-the-pc).
- Press **Log out** when finished.

When a session ends, the account stays on the panel for a short time and then logs out on
its own. The default is 120 seconds, set by **Clients -> Account panel logoff**; `0` means
never log out automatically. The last 20 seconds show a countdown such as
"Logging out in 14s". The countdown does not reset when someone touches the mouse or keyboard.

### Inserting coins from the PC

The acceptor lives at the counter, so that is where the money goes. The customer can open
an insert window from their PC:

1. The counter puts the customer on a PC.
2. On that PC the customer presses **INSERT COIN**. The server holds the coin slot for
   them for the **PC INSERT COIN window** (default 30 seconds, set in **Coins**).
3. The customer drops coins. Every drop is credited to that PC's account and the balance
   on the kiosk updates.
4. When the window closes, the customer presses **START** on the PC.

A coin restarts the window; clicking or moving the mouse does not. The counter refuses the
request if a different account is signed in there, or if the coin slot is already waiting
for another customer, so two customers' money never mixes. Pressing **INSERT COIN** while a
session is running, or while the customer's own window is open, shows the reason instead of
doing nothing.

The counter login is also a heartbeat. If the status board is closed, the login expires in
about 15 seconds instead of blocking every PC.

### Accounts and vouchers

- **Create an account:** **Accounts -> Create a user account** (username, PIN).
- **Top up:** on the account row press **Top up**, then pick a peso amount. The controls
  also include **+1 minute** and **+5 minutes** for manual adjustments; these are not counted
  as sales.
- **Vouchers:** **Vouchers** -> choose a value, press **Generate**, then copy or print the
  codes. Codes are redeemed from the admin page, not from the customer PC.
- **Rate:** the default is 25 centavos per minute, which is **P1.00 = 4 minutes**. Changing
  the rate does not change minutes already on an account.

A voucher is a prepaid block of minutes, sold for cash. Because it gives minutes rather than
pesos, a later rate change does not reprice old vouchers.

---

## Coins and the coin acceptor

### Wiring the slot

- Connect the acceptor's **COIN / pulse output** to **CTS** on the RS232 DB9 adapter
  (FTDI USB-serial). Connect the acceptor's **GND** to the adapter's **GND** (DB9 pin 5 or
  the adapter ground pin). Use the acceptor's own power supply.
- The server holds the RTS line (pin 7) high with a 10k pull-up, so the line is normally
  **idle HIGH**. Each pulse pulls it **LOW**. The reader learns the idle level when the port
  opens, so inverted wiring also works, but idle high / pulse low is the standard setup.
- Program the acceptor so pulses match money: **P1 = 1, P5 = 5, P10 = 10 pulses**.
- On the admin page, open **Coins**. Set the COM port to the one Windows gives the USB adapter
  (Device Manager -> Ports). Tick **Coin slot enabled** and press **Save**. The page reports
  `open on COMx` or the exact port error.
- Set **1 pulse (centavos)** to `100` unless your acceptor is programmed differently.

Pulses are grouped into drops. After the line is quiet for 0.7 seconds, the drop is saved as
one row: pulses times the pulse value. A P5 coin is one row with 5 pulses. A coin dropped while
nobody has the slot armed goes into **Unclaimed** until the owner assigns it from the admin
page.

### Coin log and sales report

The coin log works like a **CCTV drive**: it keeps recording and overwrites the oldest
month when the window moves forward.

- The log keeps the newest **3 calendar months**: the current month plus the two before it.
  For example, in December it holds October, November and December.
- When the first drop of a new month arrives, the window advances by one month. Only the
  **oldest whole month** is removed from memory and from the `coin_events` MySQL table. In
  January, October is deleted and November, December and January remain.
- The **Coins** tab shows the retained drops, newest first, 25 per page.
- **Sales Report** reads the same retained drops. Use **Last 3 months** to see the whole
  retained window, or pick any From and To dates inside it.

The **Sales Report** also shows:

- money collected, inserts, coins and test drops;
- **Time consumed by PC**, based on actual session play time in the selected date range.
  Pending sessions and zero-second sessions are not counted;
- top 5 accounts by coins;
- daily and monthly totals;
- **Export CSV** for the daily rows.

Test drops made with the **P1 / P5 / P10** buttons are always listed separately and are never
counted as money.

### Coin reader

The reader in the server:

- **counts pulse starts** - one pulse is one count, even when a pulse runs straight into the
  next coin;
- **adapts** its debounce window to the pulse widths and gaps it measures, so short and long
  pulses both count without changing settings;
- **rejects doubled pulses** that arrive too close together, so one coin cannot give free
  time;
- **ignores chatter** that disappears before the debounce ends.

### "What the slot is reading" panel

Under the coin settings, **What the slot is reading** explains what the server sees on the
acceptor line:

| Line on the panel | What it means |
|---|---|
| **Line: idle** | The port is open and no pulse is arriving. |
| **Line: PULSE arriving** | The line is away from idle; a pulse is in progress. |
| **Last drop** | When the last drop was saved, its pulses and peso value, and whether it came from the slot or was a simulated test. |
| **Last pulse width** | Width of the most recent pulse in milliseconds. |
| **Typical pulse / Typical gap / Start to start** | What the reader has learned from real pulses. It says "learning" until enough pulses arrive. |
| **Pulses counted / Drops counted** | Hardware counts since the server started. |
| **Chatter ignored** | Brief line changes filtered out as noise. |
| **Doubled pulses rejected** | Pulse starts rejected by the doubled-pulse guard. |
| **Reader settings in use** | The debounce and doubled-pulse cutoff currently applied. These adapt automatically. |

The verdict under the numbers tells you what to check:

- **Coin slot is switched off** - tick **Coin slot enabled** and press **Save**.
- **Cannot open COMn** - the server cannot see an acceptor on that port. Check the USB
  adapter, COM port number and cable.
- **No pulses have reached the server yet** - the port is open but the line has not moved.
  Drop a real coin. If the P1/P5/P10 test buttons work but this stays at zero, the real
  acceptor is not reaching the server. Check the wiring, port and acceptor programming.
- **The slot is sending pulses** - hardware is reaching the server. The panel shows the pulse
  width and gap it measured.

---

## Sessions, time and refunds

1. The counter or kiosk starts a session.
2. The server checks the PIN and balance, **deducts the minutes up front**, opens the
   session and writes a ledger row. Prepaid time is crash-safe.
3. The agent tells the timer to add the time.
4. If the timer rejects the request, the agent calls `/end?failed` and the server **refunds
   the full amount**. Nobody is charged for time they did not get.
5. The agent sends a heartbeat every 60 seconds and reports elapsed seconds when the session
   ends.

By default, unused minutes are **not** refunded, which matches coin behavior. Turn on
**Refund unused minutes** in the settings for a pro-rated early logout.

### If a PC loses the server

If a kiosk loses the server during paid time, its bar changes to **NO SERVER 6s** and a toast
warns the customer. If the server is still unreachable after 4 failed two-second polls (about
8 seconds), the session is cut off, the kiosk returns to the account panel, and the session is
parked. When the server comes back, the session is settled with a refund.

The server marks a PC offline after 10 seconds of silence and sweeps sessions whose kiosk has
been silent for more than 45 seconds.

### Idle auto-shutdown and logoff

On the **Clients** tab, **Kiosk behaviour** applies to every PC:

- **Idle auto-shutdown (seconds)** - shutdown counting starts 10 seconds after the agent
  opens. Logging in or playing cancels it. Set `0` to turn it off.
- **Account panel logoff (seconds)** - how long the kiosk waits after a session before logging
  the account out. Set `0` to never log out automatically.
- **Timer port** and **Timer token** - the address and secret the agents use to reach the
  timer.

Changes reach agents and the TimerStub within a few seconds.

---

## Wire your timer

The agent calls one endpoint after the server approves a session:

```text
POST http://127.0.0.1:9000/addtime
X-Timer-Token: timer-secret
Content-Type: application/json

{ "seconds": 1200, "ref": "s_ab12cd34ef56" }
```

The real timer must:

1. Verify `X-Timer-Token` and reject mismatches.
2. Be idempotent for `ref`. If a `ref` was already applied, do not add time again; return
   `{"ok":true,"duplicate":true}`. This makes agent retries safe.
3. Add `seconds` to the current session's remaining time, or start a session.
4. Return JSON with `ok: true`.

`Pisonet.TimerStub.exe` is a working example. It keeps a `HashSet` of `ref` values. For your
real timer this is usually about 20 lines: read the body, check the token, deduplicate on
`ref`, and call the same `AddSeconds()` function your coin acceptor already calls. You are
only giving that function a second input path.

> Do **not** integrate by writing directly into the timer's database. Schema changes,
> RAM-cached state and duplicate credits make that fragile. The HTTP endpoint is the contract.

---

## Remote access with Tailscale

The server listens on `http://+:8080/`, which is reachable on your LAN only. To open the
admin page from a phone or laptop on another network, use [Tailscale](https://tailscale.com/download).
It is free for personal use, needs no router change and encrypts the connection.

### On the server PC

1. Install Tailscale and sign in.
2. Start `Pisonet.Server.exe` as usual.
3. Open the Tailscale tray icon and note the `100.x.x.x` address.

### On the phone or laptop

1. Install Tailscale and sign in with the **same account**.
2. Open `http://100.x.x.x:8080/` in the browser.
3. Log in with the web admin account.

### If the page does not load

- Check that both devices show **Connected** in Tailscale.
- Allow the port in Windows Firewall (Administrator PowerShell):

```powershell
netsh advfirewall firewall add rule name="Pisonet Server" dir=in action=allow protocol=TCP localport=8080
```

- Keep the server PC awake and `Pisonet.Server.exe` running.
- On the same Wi-Fi, use `http://<server-LAN-IP>:8080/` instead. Find the IP with `ipconfig`.

### Security

- Tailscale encrypts traffic. Do **not** forward port 8080 on your router.
- Use a long, unique admin password.
- Never expose MySQL port 3306.
- The admin page uses plain HTTP inside the tailnet. Keep Tailscale running on both ends.

### Alternatives

- **Cloudflare Tunnel:** `cloudflared tunnel --url http://localhost:8080` prints a temporary
  HTTPS URL. It is convenient, but traffic goes through a third party.
- **Router port forwarding plus DDNS:** works, but it is plain HTTP and bots will find it.
  Not recommended without TLS in front.

---

## File layout

```text
build.ps1              Build script for all programs and admin.html
src/Server/            Program, API, MySQL store, models, coin slot and admin.html
src/Agent/             Kiosk, admin/setup dialogs, config, HTTP, startup
src/StatusBoard/       Counter board
src/TimerStub/         Test timer
src/Watchdog/          Keeps the agent running if it is stopped
db/schema.sql          MySQL tables and reporting views
tests/store/           Tests for the MySQL store save and retention paths
tests/server/          End-to-end server tests
tests/board/           StatusBoard layout and coin toast tests
tests/agent/           Agent bar and toast tests
tests/perf/            Performance suite (see tests/perf/README.md)
tests/qa/              QA notes for recent changes
SETUP-MYSQL.md         XAMPP and ODBC walkthrough
db.config.example      Copy to bin\db.config
installer/             Inno Setup installer source
```

---

## Security notes

- PINs are stored with **PBKDF2** (100,000 iterations and a per-user salt). Five bad attempts
  lock the account for 60 seconds.
- Each PC is identified by its network card's **MAC address** (sent as `X-Pc-Mac`), not by a
  per-PC token. An already-paired PC that still sends an old token is still accepted. MAC
  addresses can be spoofed on a local network, so keep the server on the shop LAN or behind
  Tailscale.
- The admin token is separate from customer and admin logins. Keep it off the customer PCs.
- Bind the server to the LAN only. If you expose it to the internet, put TLS in front of it;
  this build speaks plain HTTP.
- Kiosk lockdown is best-effort. A customer with local Administrator rights can still fake
  local time. Balances live on the server and are deducted there, so faking local time never
  creates balance.
- Keep the coin acceptor working as a fallback. Accounts are an addition, not a replacement.

---

## Tests

Run these from the project folder. They create throw-away MySQL databases and leave the shop
database alone.

- `build.ps1` - rebuilds all programs and copies `admin.html`.
- `tests\store\run-store-tests.ps1` - MySQL store save path, seed load and the 3-month coin
  retention window.
- `tests\server\run-coin-log-window-test.ps1` - end-to-end check that load prunes the oldest
  month and that the admin page shows the 3-month log.
- `tests\server\run-sales-report-pc-time-test.ps1` - end-to-end check for `perPcTime` and the
  **Time consumed by PC** card.
- `tests\server\run-pc-using-name-test.ps1` - admin Clients list shows the signed-in user.
- `tests\board\run-coin-credit-test.ps1` - counter coin credit and unclaimed pool flow.
- `tests\board\run-board-layout-test.ps1` - StatusBoard layout at 1440x900, 1366x768 and
  1280x720 with 10 and 50 clients.
- `tests\agent\run-bar-toast-test.ps1` - agent session bar notifications.
- `tests\perf\run-perf.ps1` - performance suite (`expected`, `sessions` and `peak` profiles)
  against a throw-away `pisonet_perf` database. See `tests\perf\README.md`. Use
  `node tests\perf\summarize.js` and `node tests\perf\check-targets.js` to report medians and
  check targets.
