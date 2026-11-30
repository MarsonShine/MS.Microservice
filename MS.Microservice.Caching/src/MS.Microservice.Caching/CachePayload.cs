namespace MS.Microservice.Caching;

// HybridCache's native string and byte[] codecs cannot distinguish null from empty.
internal static class CachePayload<T>
{
    internal static bool UsesNullMarker => typeof(T) == typeof(string) || typeof(T) == typeof(byte[]);

    internal static T Encode(T value)
    {
        if (typeof(T) == typeof(string))
        {
            if (value is null)
            {
                return (T)(object)"\0";
            }
            if (value is string text && text.StartsWith('\0'))
            {
                return (T)(object)string.Concat("\0", text);
            }
        }
        else if (typeof(T) == typeof(byte[]))
        {
            if (value is null)
            {
                return (T)(object)new byte[] { 0 };
            }
            if (value is byte[] bytes && bytes is [0, ..])
            {
                byte[] escaped = [0, .. bytes];
                return (T)(object)escaped;
            }
        }
        return value;
    }

    internal static async ValueTask<T> DecodeAsync(ValueTask<T> result)
    {
        var value = await result.ConfigureAwait(false);
        if (value is string text && text.StartsWith('\0'))
        {
            return text.Length == 1 ? default! : (T)(object)text[1..];
        }
        if (value is byte[] bytes && bytes is [0, ..])
        {
            return bytes.Length == 1 ? default! : (T)(object)bytes[1..];
        }
        return value;
    }
}
