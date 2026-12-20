namespace StockExchange.Domain.Entities;

/// <summary>
/// A company's IPO application and, once verified, the IPO itself.
/// A company representative fills it in, the officer verifies it, and it opens to investors on the opening date.
/// </summary>
public class Ipo
{
    public int Id { get; set; }

    /// <summary>The company representative (a Company user) who submitted this application.</summary>
    public int CompanyUserId { get; set; }

    public string CompanyName { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string Sector { get; set; } = "";
    public string Description { get; set; } = "";
    public string ContactEmail { get; set; } = "";
    public string ContactPhone { get; set; } = "";

    public long TotalShares { get; set; }       // shares on offer in this IPO
    public long SharesApplied { get; set; }     // total shares investors have asked for
    public decimal PricePerShare { get; set; }
    public Enums.IpoStatus Status { get; set; } = Enums.IpoStatus.Submitted;

    /// <summary>The date the company proposed in its application.</summary>
    public DateTime ProposedOpenDate { get; set; }

    /// <summary>The date the officer set on approval. The IPO opens automatically on this date.</summary>
    public DateTime? OpenDate { get; set; }

    /// <summary>Why the officer rejected the application (empty unless Rejected).</summary>
    public string RejectionReason { get; set; } = "";

    /// <summary>Who applied for and who got shares.</summary>
    public List<IpoApplication> Applications { get; set; } = new();

    public DateTime SubmittedAt { get; set; } = BusinessClock.UtcNow;
    public DateTime? ReviewedAt { get; set; }
    public DateTime? OpenedAt { get; set; }
    public DateTime? AllottedAt { get; set; }
}
