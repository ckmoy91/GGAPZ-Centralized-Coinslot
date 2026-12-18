# Setting up XAMPP + MySQL for Pisonet

Do this on the **owner/server PC** only. The client PCs never talk to MySQL
directly — they talk to `Pisonet.Server.exe`, and the server talks to MySQL.

---

## 1. Install XAMPP

1. Go to https://www.apachefriends.org/download.html
2. Download **XAMPP for Windows** (the normal installer, PHP 8.x).
3. Run the installer. Accept the defaults (`C:\xampp`).
4. When it finishes, leave **"Do you want to start the Control Panel now?"** checked.

## 2. Start the two services

In the **XAMPP Control Panel**:

1. Click **Start** next to **Apache** (this gives you phpMyAdmin).
2. Click **Start** next to **MySQL**.

Both should turn green and show a port (Apache 80/443, MySQL 3306).

> If Apache won't start, something else is using port 80 (often Skype/IIS).
> You can still use MySQL; phpMyAdmin is just a convenience.

## 3. Create the database

1. Open your browser: http://localhost/phpmyadmin
2. Click the **SQL** tab at the top.
3. Open `db\schema.sql` from this project in Notepad.
4. Select all (Ctrl+A), copy (Ctrl+C).
5. Paste into the big SQL box in phpMyAdmin.
6. Click **Go** (bottom right).

You should see a green success message. On the left you should now have a
database called **pisonet** with tables: `config`, `customers`, `ledger`,
`pcs`, `sessions`, `vouchers` and views starting with `v_`.

## 4. Set a root password (recommended)

XAMPP's `root` user starts with **no password**. That's fine on a home PC, but
if the PC is on a shared network, set one:

1. phpMyAdmin → **User accounts** tab → **root** → **Edit privileges**
2. **Change password** → set one → **Go**

Write it down. You'll put it in `db.config` later.

> If you skip this, the server will connect as `root` with an empty password.

## 5. Install the ODBC driver (needed by the .NET server)

The server uses `System.Data.Odbc`, which needs a driver installed on Windows.

Because XAMPP runs **MariaDB**, use the **MariaDB Connector/ODBC**:

1. Go to https://mariadb.com/downloads/connectors/
2. Download **Connector/ODBC** for Windows (64-bit MSI).
3. Install it with default options.

(If you prefer Oracle's driver, "MySQL Connector/ODBC 8.0" also works.)

### Find the exact driver name

1. Press **Win + R**, type `odbcad32`, press Enter.
2. Click the **Drivers** tab.
3. Look for a name like:
   - `MariaDB ODBC 3.1 Driver`
   - `MySQL ODBC 8.0 Unicode Driver`

**Remember that exact name** — you'll type it into `db.config` next.

## 6. Test the connection (optional but useful)

1. In `odbcad32`, click the **User DSN** tab → **Add**.
2. Pick the MariaDB/MySQL driver → **Finish**.
3. Fill in:
   - Name: `pisonet-test`
   - TCP/IP Server: `localhost`
   - Port: `3306`
   - User: `root`
   - Password: (blank, or the one you set)
   - Database: `pisonet`
4. Click **Test**. You should get "Connection successful".
5. Click OK, then OK again.

You can delete this test DSN later; it's only to prove the driver works.

---

## 7. Point the server at MySQL

After running `build.ps1`, a file called **`bin\db.config`** is created for you.
Open it in Notepad and set the values:

```json
{
  "Driver": "MariaDB ODBC 3.1 Driver",
  "Server": "localhost",
  "Port": 3306,
  "Database": "pisonet",
  "User": "root",
  "Password": ""
}
```

- **Driver** must be exactly what you saw in `odbcad32` → Drivers.
- **Password** is blank if you never set one for `root`.
- Keep the quotes and commas. Do not add a comma after the last line.

Then start the server normally:

```powershell
cd C:\Pisonet\bin
.\Pisonet.Server.exe
```

You want to see:

```
Storage    : MySQL / MariaDB  (C:\Pisonet\bin\db.config)
Listening  : http://+:8080/
Admin page : http://localhost:8080/
```

On first start the server **generates** the admin token and saves it to
`config.admin_token`. It never prints it, and the admin page does not ask for
it — the page is served with the token already embedded, so it logs in
automatically.

If you want to see or change it (phpMyAdmin → SQL):

```sql
SELECT admin_token FROM config WHERE id = 1;
UPDATE config SET admin_token = 'your-own-secret' WHERE id = 1;
```

Restart the server after changing it.

If it says "MySQL startup failed", the message tells you which part is wrong
(driver name, password, or schema not run).

---

## 8. Useful reports you can run in phpMyAdmin

Once the server is writing to MySQL, paste these into the **SQL** tab.

**Today's sales**
```sql
SELECT * FROM v_daily_sales ORDER BY day DESC LIMIT 7;
```

**What each PC did today**
```sql
SELECT * FROM v_pc_daily
WHERE day = CURDATE()
ORDER BY pc;
```

**Who is playing right now**
```sql
SELECT p.name AS pc, c.username, s.started_at,
       ROUND(s.actual_seconds/60,1) AS minutes_so_far
FROM sessions s
JOIN pcs p ON p.id = s.pc_id
JOIN customers c ON c.id = s.customer_id
WHERE s.status = 'active';
```

**Top customers this month**
```sql
SELECT c.username,
       COUNT(s.id) AS sessions,
       ROUND(SUM(s.actual_seconds)/60,1) AS minutes
FROM sessions s
JOIN customers c ON c.id = s.customer_id
WHERE s.started_at >= UNIX_TIMESTAMP(DATE_FORMAT(CURDATE(), '%Y-%m-01'))
GROUP BY c.username
ORDER BY minutes DESC;
```

**Unused vouchers by batch**
```sql
SELECT * FROM v_voucher_batches ORDER BY batch DESC;
```

**Every peso that moved today**
```sql
SELECT FROM_UNIXTIME(created_at) AS time, kind, minutes_delta,
       centavos_delta/100 AS pesos, ref
FROM ledger
WHERE DATE(FROM_UNIXTIME(created_at)) = CURDATE()
ORDER BY id DESC;
```

---

## 9. Backups

XAMPP keeps everything in `C:\xampp\mysql\data\pisonet`.

Two easy options:

- **phpMyAdmin** → select `pisonet` → **Export** → **Go** → save the `.sql` file.
- Or from PowerShell:
  ```powershell
  C:\xampp\mysql\bin\mysqldump.exe -u root -p pisonet > C:\Pisonet\backup.sql
  ```

Do this weekly, and copy the file to a USB drive or cloud folder.

---

## What to do next

1. Edit `bin\db.config` with your driver name and password.
2. Start `Pisonet.Server.exe` and confirm it says **Storage: MySQL**.
3. Open phpMyAdmin → database `pisonet` → table `config` and confirm the
   `admin_token` now holds a random token generated by the server (you never
   need to type it).
4. Log into the admin page with that token and add a PC.
5. Start the agent, log in, play a minute, then in phpMyAdmin run:
   ```sql
   SELECT * FROM sessions ORDER BY last_seen DESC LIMIT 5;
   ```
   You should see the session appear live.
