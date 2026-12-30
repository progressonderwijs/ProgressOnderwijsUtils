using System.Threading.Tasks;

#pragma warning disable VSTHRD200 // Use "Async" suffix — intentionally omitted for sync-lambda overloads on Task<Maybe>

namespace ProgressOnderwijsUtils.Collections;

public sealed class Maybe_Ok<TOk>(TOk value)
{
    public readonly TOk Value = value;

    public Maybe<TOk, TError> AsMaybeWithoutError<TError>()
        => this;
}

public sealed class Maybe_Error<TError>(TError error) : ICanBeInErrorState
{
    public readonly TError Error = error;

    public bool IsError()
        => true;

    public Maybe<TOk, TError> AsMaybeWithoutValue<TOk>()
        => this;
}

/// <summary>
/// A value that can be in an error state, such as a Maybe: it lets code that is generic over its result type ask whether that result is an error,
/// and it tells the analyzers which types carry the error of a write in a transaction (POU1005).
/// Asking a struct through this interface boxes it, so use it only where the type is unknown.
/// </summary>
public interface ICanBeInErrorState
{
    bool IsError();
}

/// <summary>
/// A value or an error message describing why no value is present.
/// 
/// "Maybe" can be used to pass around possibly missing or erroneous values that aren't exceptional (e.g. that should not cause a crash).
/// See the utility functions  "WhenOk", "WhenOkTry" and "ExtractToValue" for ways to handily combine values of type Maybe.
/// 
/// "Maybe" is immutable and hence thread safe (assuming the wrapped value is thread safe).
/// </summary>
public readonly struct Maybe<TOk, TError> : ICanBeInErrorState
{
    readonly object okOrError;

    Maybe(Maybe_Error<TError> error)
        => okOrError = error;

    Maybe(Maybe_Ok<TOk> ok)
        => okOrError = ok;

    /// <summary>
    /// Value: whether this Maybe is in the OK state.
    /// </summary>
    public bool IsOk()
        => IsOk(out _);

    /// <summary>
    /// Value: whether this Maybe is in the OK state.
    /// </summary>
    public bool IsOk([MaybeNullWhen(false)] out TOk okValueIfOk)
    {
        if (okOrError is Maybe_Ok<TOk> okValue) {
            okValueIfOk = okValue.Value;
            return true;
        }
        okValueIfOk = default(TOk);
        return false;
    }

    /// <summary>
    /// Value: whether this Maybe is in the Error state.
    /// </summary>
    public bool IsError()
        => IsError(out _);

    /// <summary>
    /// Value: whether this Maybe is in the Error state.
    /// </summary>
    public bool IsError([MaybeNullWhen(false)] out TError errorValueIfError)
    {
        if (okOrError is Maybe_Error<TError> errValue) {
            errorValueIfError = errValue.Error;
            return true;
        }
        errorValueIfError = default(TError);
        return false;
    }

    /// <summary>
    /// Extracts a value from the Maybe by calling either the ifOk function or the ifError function, depending on the state of the Maybe.
    /// </summary>
    [MustUseReturnValue]
    public TOut Extract<TOut>(Func<TOk, TOut> ifOk, Func<TError, TOut> ifError)
        => okOrError switch {
            Maybe_Ok<TOk> okValue => ifOk(okValue.Value),
            Maybe_Error<TError> errValue => ifError(errValue.Error),
            _ => throw new("Maybe is neither Ok nor Error."),
        };

    /// <summary>
    /// Converts an untyped error message into a specific type of failed Maybe.  This operator is a  workaround to make it easy to create an error message without redundant type info.
    /// </summary>
    [Pure]
    public static implicit operator Maybe<TOk, TError>(Maybe_Error<TError> err)
        => new(err);

    /// <summary>
    /// Converts an untyped error message into a specific type of failed Maybe.  This operator is a  workaround to make it easy to create an error message without redundant type info.
    /// </summary>
    [Pure]
    public static implicit operator Maybe<TOk, TError>(Maybe_Ok<TOk> err)
        => new(err);

    public bool TryGet([MaybeNullWhen(false)] out TOk okValueIfOk, [MaybeNullWhen(true)] out TError errorValueIfError)
    {
        switch (okOrError) {
            case Maybe_Ok<TOk> okValue:
                okValueIfOk = okValue.Value;
                errorValueIfError = default(TError);
                return true;
            case Maybe_Error<TError> errValue:
                okValueIfOk = default(TOk);
                errorValueIfError = errValue.Error;
                return false;
            default:
                throw new("Maybe is neither Ok nor Error.");
        }
    }

    public void Deconstruct(out bool isOk, out TOk? okValueIfOk, out TError? errorValueIfError)
        => isOk = TryGet(out okValueIfOk, out errorValueIfError);
}

public static class Maybe
{
    /// <summary>
    /// Creates a succesful Maybe that stores the provided value.
    /// </summary>
    [Pure]
    public static Maybe_Ok<T> Ok<T>(T val)
        => new(val);

    /// <summary>
    /// Creates a succesful Maybe value without a value.
    /// </summary>
    [Pure]
    public static Maybe_Ok<Unit> Ok()
        => new(Unit.Value);

    /// <summary>
    /// Create a failed maybe with an error state describing a failed operation.
    /// </summary>
    [Pure]
    public static Maybe_Error<TError> Error<TError>(TError error)
        => new(error);

    /// <summary>
    /// Create a failed maybe without any additional information about the error.
    /// </summary>
    [Pure]
    public static Maybe_Error<Unit> Error()
        => new(Unit.Value);

    public static Maybe<TOk, TError> Either<TOk, TError>(bool isOk, Func<TOk> whenOk, Func<TError> whenError)
        => isOk ? Ok(whenOk()).AsMaybeWithoutError<TError>() : Error(whenError());

    public static Maybe<Unit, TError> Either<TError>(bool isOk, Action whenOk, Func<TError> whenError)
        => isOk ? Ok(whenOk.ToUnitReturningFunc()()).AsMaybeWithoutError<TError>() : Error(whenError());

    public static Maybe<TOk, Unit> Either<TOk>(bool isOk, Func<TOk> whenOk, Action whenError)
        => isOk ? Ok(whenOk()).AsMaybeWithoutError<Unit>() : Error(whenError.ToUnitReturningFunc()());

    public static Maybe<TOk, TError> Either<TOk, TError>(bool isOk, TOk whenOk, TError whenError)
        => isOk ? Ok(whenOk).AsMaybeWithoutError<TError>() : Error(whenError);

    public static async Task<Maybe<TOk, TError>> EitherAsync<TOk, TError>(bool isOk, Func<Task<TOk>> whenOk, Func<Task<TError>> whenError)
        => isOk ? Ok(await whenOk().ConfigureAwait(false)).AsMaybeWithoutError<TError>() : Error(await whenError().ConfigureAwait(false));

    public static async Task<Maybe<TOk, TError>> EitherAsync<TOk, TError>(bool isOk, Func<Task<TOk>> whenOk, Func<TError> whenError)
        => isOk ? Ok(await whenOk().ConfigureAwait(false)).AsMaybeWithoutError<TError>() : Error(whenError());

    public static async Task<Maybe<TOk, TError>> EitherAsync<TOk, TError>(bool isOk, Func<TOk> whenOk, Func<Task<TError>> whenError)
        => isOk ? Ok(whenOk()).AsMaybeWithoutError<TError>() : Error(await whenError().ConfigureAwait(false));

    public static Maybe<Unit, TError> Verify<TError>(bool isOk, Func<TError> whenError)
        => isOk ? Ok().AsMaybeWithoutError<TError>() : Error(whenError());

    public static Maybe<Unit, TError> Verify<TError>(bool isOk, TError whenError)
        => isOk ? Ok().AsMaybeWithoutError<TError>() : Error(whenError);

    public static async Task<Maybe<Unit, TError>> VerifyAsync<TError>(bool isOk, Func<Task<TError>> whenError)
        => isOk ? Ok().AsMaybeWithoutError<TError>() : Error(await whenError().ConfigureAwait(false));

    /// <summary>
    /// Converts a possibly null error to a Maybe&lt;Unit, TError&gt;. When the input is null; return OK, otherwise - returns error.
    /// </summary>
    [Pure]
    public static Maybe<Unit, TError> ErrorWhenNotNull<TError>(TError? val)
        where TError : notnull
        => val is not null ? Error(val) : Ok(Unit.Value).AsMaybeWithoutError<TError>();

    /// <summary>
    /// Converts a possibly null error to a Maybe&lt;Unit, TError&gt;. When the input is null; return OK, otherwise - returns error.
    /// </summary>
    [Pure]
    public static Maybe<Unit, TError> ErrorWhenNotNull<TError>(TError? val)
        where TError : struct
        => val is not { } notNull ? Ok(Unit.Value).AsMaybeWithoutError<TError>() : Error(notNull);

    /// <summary>
    /// Converts a possibly null error to a Maybe: the error when it isn't null, otherwise ok with the value <paramref name="whenNull"/> returns.
    /// </summary>
    [Pure]
    public static Maybe<TOk, TError> ErrorWhenNotNull<TOk, TError>(TError? val, Func<TOk> whenNull)
        where TError : notnull
        => val is not null ? Error(val) : Ok(whenNull()).AsMaybeWithoutError<TError>();

    /// <summary>
    /// Converts a possibly null error to a Maybe: the error when it isn't null, otherwise ok with the value <paramref name="whenNull"/> returns.
    /// </summary>
    [Pure]
    public static Maybe<TOk, TError> ErrorWhenNotNull<TOk, TError>(TError? val, Func<TOk> whenNull)
        where TError : struct
        => val is not { } notNull ? Ok(whenNull()).AsMaybeWithoutError<TError>() : Error(notNull);

    /// <summary>
    /// Converts a possibly null okValue to a Maybe&lt;TOk, Unit&gt;. When the input is null; return errors, otherwise returns ok.
    /// </summary>
    [Pure]
    public static Maybe<TOk, Unit> OkWhenNotNull<TOk>(TOk? val)
        where TOk : notnull
        => val is not null ? Ok(val).AsMaybeWithoutError<Unit>() : Error(Unit.Value);

    /// <summary>
    /// Converts a possibly null okValue to a Maybe&lt;TOk, Unit&gt;. When the input is null; return errors, otherwise returns ok.
    /// </summary>
    [Pure]
    public static Maybe<TOk, Unit> OkWhenNotNull<TOk>(TOk? val)
        where TOk : struct
        => val is { } notNull ? Ok(notNull).AsMaybeWithoutError<Unit>() : Error(Unit.Value);

    /// <summary>
    /// Converts a possibly null value to a Maybe: ok with the value when it isn't null, otherwise the error <paramref name="whenNull"/> returns.
    /// Unlike <see cref="Either{TOk,TError}(bool,Func{TOk},Func{TError})"/> with a null check, the ok value is known not to be null, also
    /// in a generic method on a <c>notnull</c> type.
    /// </summary>
    [Pure]
    public static Maybe<TOk, TError> OkWhenNotNull<TOk, TError>(TOk? val, Func<TError> whenNull)
        where TOk : notnull
        => val is not null ? Ok(val).AsMaybeWithoutError<TError>() : Error(whenNull());

    /// <summary>
    /// Converts a possibly null value to a Maybe: ok with the value when it isn't null, otherwise the error <paramref name="whenNull"/> returns.
    /// </summary>
    [Pure]
    public static Maybe<TOk, TError> OkWhenNotNull<TOk, TError>(TOk? val, Func<TError> whenNull)
        where TOk : struct
        => val is { } notNull ? Ok(notNull).AsMaybeWithoutError<TError>() : Error(whenNull());

    /// <summary>
    /// Usage: Maybe.Try( () => Some.Thing.That(Can.Fail())).Catch&lt;SomeException&gt;()
    /// </summary>
    public static MaybeTryBody Try(Action tryBody)
        => new(tryBody);

    /// <summary>
    /// Usage: Maybe.Try( () => Some.Thing.That(Can.Fail())).Catch&lt;SomeException&gt;()
    /// </summary>
    public static MaybeTryBody<TOk> Try<TOk>(Func<TOk> tryBody)
        => new(tryBody);

    /// <summary>
    /// Usage: await Maybe.TryAsync( async () => await Some.Thing.That(Can.Fail())).Catch&lt;SomeException&gt;()
    /// </summary>
    public static MaybeTryBodyAsync TryAsync(Func<Task> tryBody)
        => new(tryBody);

    /// <summary>
    /// Usage: await Maybe.TrAsyncy( async () => await Some.Thing.That(Can.Fail())).Catch&lt;SomeException&gt;()
    /// </summary>
    public static MaybeTryBodyAsync<TOk> TryAsync<TOk>(Func<Task<TOk>> tryBody)
        => new(tryBody);
}

public readonly struct MaybeTryBody(Action tryBody)
{
    public Maybe<Unit, TError> Catch<TError>()
        where TError : Exception
    {
        try {
            tryBody();
            return Maybe.Ok();
        } catch (TError e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public Maybe<Unit, Exception> Finally(Action cleanup)
    {
        try {
            Utils.TryWithCleanup(tryBody, cleanup);
            return Maybe.Ok();
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public async Task<Maybe<Unit, Exception>> FinallyAsync(Func<Task> cleanup)
    {
        try {
            await Utils.TryWithCleanupAsync(tryBody, cleanup).ConfigureAwait(false);
            return Maybe.Ok();
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }
}

public readonly struct MaybeTryBody<TOk>(Func<TOk> tryBody)
{
    public Maybe<TOk, TError> Catch<TError>()
        where TError : Exception
    {
        try {
            return Maybe.Ok(tryBody());
        } catch (TError e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public Maybe<TOk, Exception> Finally(Action cleanup)
    {
        try {
            return Maybe.Ok(Utils.TryWithCleanup(tryBody, cleanup));
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public async Task<Maybe<TOk, Exception>> FinallyAsync(Func<Task> cleanup)
    {
        try {
            return Maybe.Ok(await Utils.TryWithCleanupAsync(tryBody, cleanup).ConfigureAwait(false));
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }
}

public readonly struct MaybeTryBodyAsync(Func<Task> tryBody)
{
    public async Task<Maybe<Unit, TError>> Catch<TError>()
        where TError : Exception
    {
        try {
            await tryBody().ConfigureAwait(false);
            return Maybe.Ok();
        } catch (TError e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public async Task<Maybe<Unit, Exception>> Finally(Action cleanup)
    {
        try {
            await Utils.TryWithCleanup(tryBody, cleanup).ConfigureAwait(false);
            return Maybe.Ok();
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public async Task<Maybe<Unit, Exception>> FinallyAsync(Func<Task> cleanup)
    {
        try {
            await Utils.TryWithCleanupAsync(tryBody, cleanup).ConfigureAwait(false);
            return Maybe.Ok();
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }
}

public readonly struct MaybeTryBodyAsync<TOk>(Func<Task<TOk>> tryBody)
{
    public async Task<Maybe<TOk, TError>> Catch<TError>()
        where TError : Exception
    {
        try {
            return Maybe.Ok(await tryBody().ConfigureAwait(false));
        } catch (TError e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public async Task<Maybe<TOk, Exception>> Finally(Action cleanup)
    {
        try {
            return Maybe.Ok(await Utils.TryWithCleanup(tryBody, cleanup).ConfigureAwait(false));
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }

    /// <summary>
    /// Executes a computation with reliable cleanup (like try...finally or using(...) {}).
    /// When both computation and cleanup throw exceptions, wraps both exceptions in an AggregateException.
    /// Instead of throwing, this method returns exceptions in a Maybe.Error().
    /// </summary>
    public async Task<Maybe<TOk, Exception>> FinallyAsync(Func<Task> cleanup)
    {
        try {
            return Maybe.Ok(await Utils.TryWithCleanupAsync(tryBody, cleanup).ConfigureAwait(false));
        } catch (Exception e) {
            return Maybe.Error(e);
        }
    }
}
