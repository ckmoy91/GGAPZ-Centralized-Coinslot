using System.Collections.Generic;

namespace Pisonet.Server
{
    public class Config
    {
        public int CentavosPerMinute { get; set; }
        public int MinMinutes { get; set; }
        public int MaxMinutes { get; set; }
        public bool RefundUnused { get; set; }
        public string AdminToken { get; set; }
        public string AgentAdminPin { get; set; }
        public long ReportResetAt { get; set; }
        public bool AllowRegister { get; set; }
        public int IdleShutdownSeconds { get; set; }
        // When true, every other application is silenced while the kiosk shows a
        // no-payment screen, and released again during paid time.
        public bool MuteOtherApps { get; set; }
        // ---- coin slot (one central acceptor, plugged into the server PC) ----
        // Off until the owner turns it on, so a machine without an acceptor is
        // never waiting on a COM port that does not exist.
        public bool CoinEnabled { get; set; }
        // What one pulse is worth. The 1239A is programmed so pulses are
        // proportional to the coin: P1=1,P5=5,P10=10 -> 100 here.
        public int CoinPulseCentavos { get; set; }
        // How long a customer has to drop money after pressing "Insert coins".
        public int CoinArmSeconds { get; set; }
        // How long the kiosk's account panel stays up with nobody touching it before
        // it logs the customer out again. 0 = stay until someone logs out by hand.
        public int PanelLogoutSeconds { get; set; }
        // How long a kiosk's INSERT COIN keeps the counter slot open for that
        // account, so money dropped at the counter reaches the right PC.
        public int CoinInsertSeconds { get; set; }
        public string CoinComPort { get; set; }

        public Config()
        {
            CentavosPerMinute = 25;   // P1.00 = 4 minutes
            MinMinutes = 1;
            MaxMinutes = 240;
            RefundUnused = false;
            AdminToken = "";
            AgentAdminPin = "1234";
            ReportResetAt = 0;
            AllowRegister = true;
            IdleShutdownSeconds = 180;
            MuteOtherApps = true;
            CoinEnabled = false;
            CoinPulseCentavos = 100;   // one pulse = P1.00
            CoinArmSeconds = 120;
            PanelLogoutSeconds = 120;
            CoinInsertSeconds = 30;
            CoinComPort = "COM3";
        }
    }

    public class Pc
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string TokenHash { get; set; }
        public string TokenPlain { get; set; }
        public string MacAddress { get; set; }
        public string PendingCommand { get; set; }
        public bool ScreenWatch { get; set; }
        public long LastSeen { get; set; }
        public string Status { get; set; }
        // Which customer the counter last put on this PC. The kiosk's account panel
        // shows them, and this is saved in MySQL so a server restart does not blank
        // every panel in the shop.
        public int AssignedCustomer { get; set; }

        public Pc() { Name = ""; TokenHash = ""; TokenPlain = ""; MacAddress = ""; PendingCommand = ""; Status = "active"; }
    }

    public class Customer
    {
        public int Id { get; set; }
        public string Username { get; set; }
        public string PinHash { get; set; }
        public string PinSalt { get; set; }
        public string PinPlain { get; set; }
        public string Role { get; set; }
        public int BalanceMinutes { get; set; }
        public string Status { get; set; }
        public long CreatedAt { get; set; }

        public Customer() { Username = ""; PinHash = ""; PinSalt = ""; PinPlain = ""; Role = "customer"; Status = "active"; }
    }

    public class LedgerEntry
    {
        public long Id { get; set; }
        public int CustomerId { get; set; }
        public int MinutesDelta { get; set; }
        public int CentavosDelta { get; set; }
        public string Kind { get; set; }      // topup | session | voucher | refund | adjust
        public string Ref { get; set; }
        public int BalanceAfter { get; set; }
        public long CreatedAt { get; set; }
    }

    public class Session
    {
        public string Id { get; set; }
        public int PcId { get; set; }
        public int CustomerId { get; set; }
        public long StartedAt { get; set; }
        public int PlannedMinutes { get; set; }
        public long LastSeen { get; set; }
        public int ActualSeconds { get; set; }
        public string Status { get; set; }    // active | closed

        public Session() { Id = ""; Status = "active"; }
    }

    public class Voucher
    {
        public string Code { get; set; }
        public int Minutes { get; set; }
        public int ValueCentavos { get; set; }
        public string Batch { get; set; }
        public long CreatedAt { get; set; }
        public long ExpiresAt { get; set; }
        public string Status { get; set; }    // active | redeemed | void | expired
        public long RedeemedAt { get; set; }
        public int RedeemedBy { get; set; }
        // When the code was last exported to a file. 0 means never exported, so
        // the panel can hand out the next 25 codes on the next export instead of
        // printing the same ones twice.
        public long ExportedAt { get; set; }

        public Voucher() { Code = ""; Batch = ""; Status = "active"; }
    }

    // One physical coin drop at the central acceptor.
    // Pulses x CoinPulseCentavos is the money; CustomerId 0 means it arrived while
    // nobody had the slot armed, so it sits in the unclaimed pool until the owner
    // assigns it from the admin panel. Nothing is ever thrown away.
    public class CoinEvent
    {
        public string Id { get; set; }
        public long At { get; set; }
        public int Pulses { get; set; }
        public int Centavos { get; set; }
        public int Minutes { get; set; }
        public int PcId { get; set; }
        public int CustomerId { get; set; }
        public string Note { get; set; }      // auto | assigned | sim

        public CoinEvent() { Id = ""; Note = ""; }
    }

    public class Db
    {
        public Config Config { get; set; }
        public List<Pc> Pcs { get; set; }
        public List<Customer> Customers { get; set; }
        public List<LedgerEntry> Ledger { get; set; }
        public List<Session> Sessions { get; set; }
        public List<Voucher> Vouchers { get; set; }
        // Money that physically arrived through the coin slot. One row per coin
        // drop (a burst of pulses), never per pulse, so reports stay readable.
        public List<CoinEvent> Coins { get; set; }
        public int NextPcId { get; set; }
        public int NextCustomerId { get; set; }
        public long NextLedgerId { get; set; }

        public Db()
        {
            Config = new Config();
            Pcs = new List<Pc>();
            Customers = new List<Customer>();
            Ledger = new List<LedgerEntry>();
            Sessions = new List<Session>();
            Vouchers = new List<Voucher>();
            Coins = new List<CoinEvent>();
            NextPcId = 1;
            NextCustomerId = 1;
            NextLedgerId = 1;
        }
    }
}
