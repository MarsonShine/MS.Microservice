using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace MS.Microservice.Http.Resilience;

public static class HttpClientBuilderExtensions
{
    extension(IHttpClientBuilder builder)
    {
        /// <summary>Adds the standard resilience pipeline with retries limited to GET, HEAD, OPTIONS and TRACE.</summary>
        public IHttpClientBuilder AddMsHttpResilience(Action<HttpStandardResilienceOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.AddStandardResilienceHandler(options =>
            {
                configure?.Invoke(options);
                var shouldHandle = options.Retry.ShouldHandle;
                options.Retry.ShouldHandle = args =>
                    args.Context.GetRequestMessage()?.Method.Method is "GET" or "HEAD" or "OPTIONS" or "TRACE"
                        ? shouldHandle(args)
                        : ValueTask.FromResult(false);
            });
            return builder;
        }
    }
}
