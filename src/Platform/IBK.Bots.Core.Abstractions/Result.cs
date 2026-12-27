using System.Diagnostics.CodeAnalysis;

namespace IBK.Bots.Core.Abstractions;

/// <summary>Outcome of an operation without a value: success or an <see cref="AppError"/>.</summary>
public readonly record struct Result
{
    private Result(AppError? error) => Error = error;

    /// <summary>The failure, or <see langword="null"/> on success.</summary>
    public AppError? Error { get; }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    public static Result Ok() => new(null);

    public static Result Fail(AppError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(error);
    }

    /// <summary>Successful <see cref="Result{TValue}"/> (factories live here: CA1000 keeps generic types free of static members).</summary>
    public static Result<TValue> Ok<TValue>(TValue value) => value;

    /// <summary>Failed <see cref="Result{TValue}"/>.</summary>
    public static Result<TValue> Fail<TValue>(AppError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error;
    }

    public static implicit operator Result(AppError error) => Fail(error);

    public override string ToString() => IsSuccess ? "Ok" : Error.ToString();
}

/// <summary>Outcome of an operation with a value: <typeparamref name="TValue"/> or an <see cref="AppError"/>.</summary>
public readonly record struct Result<TValue>
{
    private readonly TValue? _value;

    private Result(TValue? value, AppError? error)
    {
        _value = value;
        Error = error;
    }

    /// <summary>The failure, or <see langword="null"/> on success.</summary>
    public AppError? Error { get; }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    /// <summary>The value of a successful result; reading it from a failed result is a programming error.</summary>
    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Value requested from a failed result: {Error}");

    public bool TryGet([MaybeNullWhen(false)] out TValue value)
    {
        value = _value;
        return IsSuccess;
    }

    public static implicit operator Result<TValue>(TValue value) => new(value, null);

    public static implicit operator Result<TValue>(AppError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(default, error);
    }

    public override string ToString() => IsSuccess ? $"Ok({_value})" : Error.ToString();
}
