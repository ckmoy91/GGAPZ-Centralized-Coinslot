-- Pisonet schema for XAMPP / MariaDB / MySQL
-- Paste this whole file into phpMyAdmin -> SQL tab -> Go.
-- It is safe to run once. Re-running will fail on "already exists";
-- drop the database first if you want a clean reset.

CREATE DATABASE IF NOT EXISTS pisonet CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
USE pisonet;

-- ----------------------------------------------------------------- settings
CREATE TABLE IF NOT EXISTS config (
  id                 TINYINT PRIMARY KEY DEFAULT 1,
  centavos_per_minute INT NOT NULL,
  min_minutes        INT NOT NULL,
  max_minutes        INT NOT NULL,
  refund_unused      TINYINT(1) NOT NULL,
  admin_token        VARCHAR(128) NOT NULL,
  agent_admin_pin    VARCHAR(64) NOT NULL DEFAULT '1234',
  report_reset_at    BIGINT NOT NULL DEFAULT 0,
  allow_register     TINYINT(1) NOT NULL DEFAULT 1,
  idle_shutdown_seconds INT NOT NULL DEFAULT 180,
  panel_logout_seconds INT NOT NULL DEFAULT 120,
  mute_other_apps    TINYINT(1) NOT NULL DEFAULT 1,
  coin_enabled       TINYINT(1) NOT NULL DEFAULT 0,
  coin_pulse_centavos INT NOT NULL DEFAULT 100,
  coin_arm_seconds   INT NOT NULL DEFAULT 120,
  coin_insert_seconds INT NOT NULL DEFAULT 30,
  coin_com_port      VARCHAR(32) NOT NULL DEFAULT 'COM3'
);

-- ---------------------------------------------------------------- coin slot
-- Money that physically arrived through the central coin acceptor.
-- One row per coin drop (a burst of pulses). customer_id 0 = unclaimed: it
-- arrived while nobody had the slot armed, and waits for the owner to assign
-- it. Rows are never deleted, so takings always reconcile against the ledger.
CREATE TABLE IF NOT EXISTS coin_events (
  id          VARCHAR(40) PRIMARY KEY,
  at          BIGINT NOT NULL,
  pulses      INT NOT NULL,
  centavos    INT NOT NULL,
  minutes     INT NOT NULL,
  pc_id       INT NOT NULL DEFAULT 0,
  customer_id INT NOT NULL DEFAULT 0,
  note        VARCHAR(16) NOT NULL DEFAULT '',
  INDEX idx_coins_at (at),
  INDEX idx_coins_customer (customer_id)
);

-- ----------------------------------------------------------------- client PCs
CREATE TABLE IF NOT EXISTS pcs (
  id         INT AUTO_INCREMENT PRIMARY KEY,
  name        VARCHAR(64) NOT NULL UNIQUE,
  token_hash  CHAR(64) NOT NULL,
  token_plain VARCHAR(128) NOT NULL DEFAULT '',
  mac_address VARCHAR(32) NOT NULL DEFAULT '',
  pending_command VARCHAR(32) NOT NULL DEFAULT '',
  screen_watch TINYINT(1) NOT NULL DEFAULT 0,
  last_seen  BIGINT NOT NULL DEFAULT 0,
  status     VARCHAR(16) NOT NULL DEFAULT 'active',
  assigned_customer INT NOT NULL DEFAULT 0
);

-- ----------------------------------------------------------------- customers
CREATE TABLE IF NOT EXISTS customers (
  id              INT AUTO_INCREMENT PRIMARY KEY,
  username        VARCHAR(32) NOT NULL UNIQUE,
  pin_hash        VARCHAR(128) NOT NULL,
  pin_salt        VARCHAR(64) NOT NULL,
  pin_plain       VARCHAR(16) NOT NULL DEFAULT '',
  `role`          VARCHAR(16) NOT NULL DEFAULT 'customer',
  balance_minutes INT NOT NULL DEFAULT 0,
  status          VARCHAR(16) NOT NULL DEFAULT 'active',
  created_at      BIGINT NOT NULL
);

-- ----------------------------------------------------------------- money/time trail
CREATE TABLE IF NOT EXISTS ledger (
  id             BIGINT AUTO_INCREMENT PRIMARY KEY,
  customer_id    INT NOT NULL,
  minutes_delta  INT NOT NULL,
  centavos_delta INT NOT NULL,
  kind           VARCHAR(24) NOT NULL,   -- topup | session | voucher | refund | refund_unused | adjust
  ref            VARCHAR(64) NOT NULL,
  balance_after  INT NOT NULL,
  created_at     BIGINT NOT NULL,
  INDEX idx_ledger_customer (customer_id, created_at),
  INDEX idx_ledger_kind (kind, created_at)
);

-- ----------------------------------------------------------------- play sessions
CREATE TABLE IF NOT EXISTS sessions (
  id             VARCHAR(40) PRIMARY KEY,
  pc_id          INT NOT NULL,
  customer_id    INT NOT NULL,
  started_at     BIGINT NOT NULL,
  planned_minutes INT NOT NULL,
  last_seen      BIGINT NOT NULL,
  actual_seconds INT NOT NULL DEFAULT 0,
  status         VARCHAR(16) NOT NULL DEFAULT 'active',
  INDEX idx_sessions_pc (pc_id, status),
  INDEX idx_sessions_started (started_at)
);

-- ----------------------------------------------------------------- vouchers
CREATE TABLE IF NOT EXISTS vouchers (
  code           VARCHAR(20) PRIMARY KEY,
  minutes        INT NOT NULL,
  value_centavos INT NOT NULL,
  batch          VARCHAR(40) NOT NULL,
  created_at     BIGINT NOT NULL,
  expires_at     BIGINT NOT NULL,
  status         VARCHAR(16) NOT NULL DEFAULT 'active',
  redeemed_at    BIGINT NOT NULL DEFAULT 0,
  redeemed_by    INT NOT NULL DEFAULT 0,
  exported_at    BIGINT NOT NULL DEFAULT 0,
  INDEX idx_vouchers_batch (batch),
  INDEX idx_vouchers_status (status)
);

-- ----------------------------------------------------------------- defaults
INSERT INTO config (id, centavos_per_minute, min_minutes, max_minutes, refund_unused, admin_token, agent_admin_pin)
SELECT 1, 25, 1, 240, 0, 'CHANGE-THIS-TO-A-LONG-RANDOM-TOKEN', '1234'
WHERE NOT EXISTS (SELECT 1 FROM config WHERE id = 1);

-- ----------------------------------------------------------------- reporting views
-- Daily cash-in: top-ups + redeemed vouchers, plus play time.
CREATE OR REPLACE VIEW v_daily_sales AS
SELECT
  DATE(FROM_UNIXTIME(created_at)) AS day,
  SUM(CASE WHEN kind = 'topup'   THEN centavos_delta ELSE 0 END) / 100.0 AS topup_pesos,
  SUM(CASE WHEN kind = 'voucher' THEN centavos_delta ELSE 0 END) / 100.0 AS voucher_pesos,
  (SUM(CASE WHEN kind = 'topup'   THEN centavos_delta ELSE 0 END)
 + SUM(CASE WHEN kind = 'voucher' THEN centavos_delta ELSE 0 END)) / 100.0 AS total_pesos,
  COUNT(*) AS ledger_entries
FROM ledger
GROUP BY DATE(FROM_UNIXTIME(created_at));

-- What each PC did each day: sessions and minutes.
CREATE OR REPLACE VIEW v_pc_daily AS
SELECT
  p.name AS pc,
  DATE(FROM_UNIXTIME(s.started_at)) AS day,
  COUNT(*) AS sessions,
  ROUND(SUM(s.actual_seconds) / 60.0, 1) AS minutes_played,
  ROUND(SUM(s.planned_minutes), 0) AS minutes_sold
FROM sessions s
JOIN pcs p ON p.id = s.pc_id
GROUP BY p.name, DATE(FROM_UNIXTIME(s.started_at));

-- Per-customer activity.
CREATE OR REPLACE VIEW v_customer_activity AS
SELECT
  c.id,
  c.username,
  c.balance_minutes,
  c.status,
  COUNT(s.id) AS sessions,
  ROUND(COALESCE(SUM(s.actual_seconds), 0) / 60.0, 1) AS minutes_played,
  MAX(FROM_UNIXTIME(s.started_at)) AS last_played
FROM customers c
LEFT JOIN sessions s ON s.customer_id = c.id
GROUP BY c.id, c.username, c.balance_minutes, c.status;

-- Account list for phpMyAdmin: username, balance, status, registration time.
CREATE OR REPLACE VIEW v_customer_accounts AS
SELECT
  id,
  username,
  pin_plain,
  balance_minutes,
  status,
  FROM_UNIXTIME(created_at) AS registered_at
FROM customers;

-- Voucher batches and how many are still unused.
CREATE OR REPLACE VIEW v_voucher_batches AS
SELECT
  batch,
  COUNT(*) AS total,
  SUM(CASE WHEN status = 'active'   THEN 1 ELSE 0 END) AS unused,
  SUM(CASE WHEN status = 'redeemed' THEN 1 ELSE 0 END) AS redeemed,
  SUM(CASE WHEN status = 'void'     THEN 1 ELSE 0 END) AS voided,
  ROUND(SUM(value_centavos) / 100.0, 2) AS face_value_pesos
FROM vouchers
GROUP BY batch;
