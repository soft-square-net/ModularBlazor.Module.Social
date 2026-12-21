namespace soft.square.net.WebApi.Modules.Social.UseCases;

public static class NetworkResults
{
    /// <summary>A failed network call as the use case's failed result (400 for what the caller can fix, 503 for what is the network's).</summary>
    public static Result<T> ToResult<T>(this NetworkError error) => error.Kind switch
    {
        NetworkErrorKind.Token or NetworkErrorKind.Rejected => Result<T>.Invalid(new ValidationError(error.Message)),
        _ => Result<T>.Unavailable(error.Message)
    };

    public static int PageOrDefault(int page) => page < 1 ? 1 : page;
}
