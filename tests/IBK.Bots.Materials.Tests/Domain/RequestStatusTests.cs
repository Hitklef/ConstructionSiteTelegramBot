using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Tests.Domain;

/// <summary>
/// The status of a request position is read off its row, never stored (DB_SCHEMA §4). This is the
/// precedence as a table: whatever else is true, a refusal outranks everything and a withdrawal outranks the rest.
/// </summary>
public sealed class RequestStatusTests
{
    private static readonly DateTimeOffset When = new(2026, 9, 21, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NothingHasHappenedYet() =>
        Assert.Equal(RequestStatuses.New, RequestStatuses.Of(new RequestItemFacts(10)));

    [Fact]
    public void TheOfficeApprovedIt() =>
        Assert.Equal(RequestStatuses.Approved, RequestStatuses.Of(new RequestItemFacts(10, ApprovedAt: When)));

    [Fact]
    public void SomebodyOrderedIt() =>
        Assert.Equal(RequestStatuses.Ordered, RequestStatuses.Of(new RequestItemFacts(10, ApprovedAt: When, OrderedAt: When)));

    [Fact]
    public void SomeOfItArrived() =>
        Assert.Equal(RequestStatuses.Partial, RequestStatuses.Of(new RequestItemFacts(10, 4, ApprovedAt: When, OrderedAt: When)));

    [Fact]
    public void AllOfItArrived() =>
        Assert.Equal(RequestStatuses.Done, RequestStatuses.Of(new RequestItemFacts(10, 10, ApprovedAt: When, OrderedAt: When)));

    [Fact]
    public void MoreThanAskedForIsStillDone() =>
        Assert.Equal(RequestStatuses.Done, RequestStatuses.Of(new RequestItemFacts(10, 12, ApprovedAt: When)));

    [Fact]
    public void ARefusalOutranksEverything() =>
        Assert.Equal(
            RequestStatuses.Rejected,
            RequestStatuses.Of(new RequestItemFacts(10, 10, ApprovedAt: When, RejectedAt: When, OrderedAt: When, CancelledAt: When)));

    [Fact]
    public void AWithdrawalOutranksWhatFollowedIt() =>
        Assert.Equal(RequestStatuses.Cancelled, RequestStatuses.Of(new RequestItemFacts(10, 0, ApprovedAt: When, CancelledAt: When)));

    [Theory]
    [InlineData(RequestStatuses.New, true)]
    [InlineData(RequestStatuses.Approved, true)]
    [InlineData(RequestStatuses.Ordered, false)]
    [InlineData(RequestStatuses.Partial, false)]
    [InlineData(RequestStatuses.Done, false)]
    [InlineData(RequestStatuses.Rejected, false)]
    [InlineData(RequestStatuses.Cancelled, false)]
    public void AForemanTakesBackOnlyWhatNobodyHasActedOn(string status, bool canCancel) =>
        Assert.Equal(canCancel, RequestStatuses.CanCancel(status));

    [Fact]
    public void ARequestShowsTheStatusThatNeedsAttentionFirst()
    {
        Assert.Equal(RequestStatuses.New, RequestStatuses.Worst([RequestStatuses.Done, RequestStatuses.New, RequestStatuses.Ordered]));
        Assert.Equal(RequestStatuses.Ordered, RequestStatuses.Worst([RequestStatuses.Done, RequestStatuses.Ordered]));
        Assert.Equal(RequestStatuses.Done, RequestStatuses.Worst([RequestStatuses.Done, RequestStatuses.Rejected]));
        Assert.Equal(RequestStatuses.New, RequestStatuses.Worst([]));
    }

    [Theory]
    [InlineData("SON", 45, "SON-00045")]
    [InlineData("son", 1, "SON-00001")]
    [InlineData("VOL", 123456, "VOL-123456")]
    public void TheNumberSaysWhichSiteItBelongsTo(string code, long sequence, string expected) =>
        Assert.Equal(expected, PublicId.Of(code, sequence));
}
