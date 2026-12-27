namespace StockExchange.Domain.Enums;

/// <summary>What a user is allowed to do in the simulator.</summary>
public enum UserRole
{
    Admin = 0,      // has access to everything
    Officer = 1,   // looks after IPO confirmations and allotment
    Investor = 2,  // trades and applies for IPOs
    Company = 3    // a company representative who applies for an IPO
}

/// <summary>How a deposit was paid for (all of them are fake, pretend money).</summary>
public enum PaymentMethod
{
    ESewa = 0,
    BankTransfer = 1,
    Khalti = 2,
    ESewaSandbox = 3,
    AdminGrant = 4
}

/// <summary>Payment providers accepted by the sandbox checkout.</summary>
public enum PaymentProvider
{
    ESewa = 0,
    Khalti = 1
}

public enum PaymentAttemptStatus
{
    Pending = 0,
    Completed = 1,
    Failed = 2
}

/// <summary>Where a deposit stands. All mock deposits succeed straight away.</summary>
public enum DepositStatus
{
    Pending = 0,
    Completed = 1,
    Failed = 2
}

/// <summary>Buy means "I want to buy shares", Sell means "I want to sell shares".</summary>
public enum OrderSide
{
    Buy = 0,
    Sell = 1
}

/// <summary>Market orders take whatever price is available; limit orders name their price.</summary>
public enum OrderType
{
    Market = 0,
    Limit = 1
}

public enum OrderStatus
{
    Open = 0,        // still waiting in the order book
    PartiallyFilled = 1,
    Filled = 2,      // every share was traded
    Cancelled = 3
}

/// <summary>
/// Where an IPO application stands.
/// Submitted -> Upcoming (verified by the officer, waiting for its opening date) -> Open -> Allotted (or Closed).
/// A Submitted application can also be Rejected and sent back to the company for editing.
/// </summary>
public enum IpoStatus
{
    Submitted = 0,   // waiting for the officer to review
    Upcoming = 1,    // verified and scheduled; opens on its opening date
    Rejected = 2,    // sent back to the company with a reason
    Open = 3,        // open for investor applications
    Allotted = 4,    // shares have been handed out and the company is listed
    Closed = 5       // closed without allotment
}

public enum IpoApplicationStatus
{
    Applied = 0,
    Allotted = 1,
    NotAllotted = 2
}

/// <summary>Durable lifecycle for opt-in simulated expansion investors.</summary>
public enum StrategyParticipantState
{
    PendingFunding = 0,
    ReadyToApply = 1,
    Active = 2,
    Draining = 3,
    Stopped = 4
}
