using MessagePack;
using MessagePack.Resolvers;

namespace Hell.Backend;

public static class MessagePackHelper
{
    public static readonly MessagePackSerializerOptions Options =
        MessagePackSerializerOptions.Standard
            .WithResolver(ContractlessStandardResolver.Instance);

    public static async Task<T> ReadAsync<T>(HttpRequest request)
    {
        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms);
        return MessagePackSerializer.Deserialize<T>(ms.ToArray(), Options);
    }

    public static IResult Result<T>(T value)
    {
        byte[] bytes = MessagePackSerializer.Serialize(value, Options);
        return Results.Bytes(bytes, "application/x-msgpack");
    }

    public static IResult Empty()
    {
        byte[] bytes = MessagePackSerializer.Serialize(new Dictionary<string, object>(), Options);
        return Results.Bytes(bytes, "application/x-msgpack");
    }
}