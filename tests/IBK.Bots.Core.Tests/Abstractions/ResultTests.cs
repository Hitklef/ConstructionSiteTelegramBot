using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Tests.Abstractions;

public sealed class ResultTests
{
    private static readonly AppError SampleError = new("test.failed", ErrorLevel.Error, "something went wrong");

    [Fact]
    public void OkIsSuccessWithoutError()
    {
        Result result = Result.Ok();

        Assert.True(result.IsSuccess);
        Assert.Null(result.Error);
        Assert.Equal("Ok", result.ToString());
    }

    [Fact]
    public void FailCarriesTheError()
    {
        Result result = Result.Fail(SampleError);

        Assert.False(result.IsSuccess);
        Assert.Same(SampleError, result.Error);
        Assert.Equal("[test.failed/Error] something went wrong", result.ToString());
    }

    [Fact]
    public void AppErrorConvertsImplicitlyToFailedResult()
    {
        Result result = SampleError;

        Assert.False(result.IsSuccess);
        Assert.Equal(SampleError, result.Error);
    }

    [Fact]
    public void FailRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => Result.Fail(null!));
        Assert.Throws<ArgumentNullException>(() => Result.Fail<int>(null!));
    }

    [Fact]
    public void ValueResultExposesTheValueOnSuccess()
    {
        Result<int> result = 42;

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
        Assert.True(result.TryGet(out int value));
        Assert.Equal(42, value);
        Assert.Equal(result, Result.Ok(42));
        Assert.Equal("Ok(42)", result.ToString());
    }

    [Fact]
    public void ValueResultHidesTheValueOnFailure()
    {
        Result<string> result = SampleError;

        Assert.False(result.IsSuccess);
        Assert.Same(SampleError, result.Error);
        Assert.False(result.TryGet(out string? value));
        Assert.Null(value);
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => result.Value);
        Assert.Contains("test.failed", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResultsWithEqualContentAreEqual()
    {
        Assert.Equal(Result.Ok(), Result.Ok());
        Assert.Equal(Result.Ok(1), Result.Ok(1));
        Assert.NotEqual(Result.Ok(1), Result.Ok(2));
        Assert.Equal(Result.Fail<int>(SampleError), Result.Fail<int>(SampleError));
        Assert.Equal(Result.Fail(SampleError), Result.Fail(SampleError));
    }

    [Fact]
    public void AppErrorRendersCodeLevelAndDetail()
    {
        AppError error = new("materials.invoice_unreadable", ErrorLevel.Notice, "OCR confidence 0.31")
        {
            Cause = new InvalidOperationException("boom"),
        };

        Assert.Equal("[materials.invoice_unreadable/Notice] OCR confidence 0.31", error.ToString());
        Assert.IsType<InvalidOperationException>(error.Cause);
    }
}
