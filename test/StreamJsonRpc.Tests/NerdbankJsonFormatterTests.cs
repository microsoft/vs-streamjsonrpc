// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Json;
using Nerdbank.Streams;
using JsonReader = Nerdbank.Json.JsonReader;
using JsonWriter = Nerdbank.Json.JsonWriter;

public partial class NerdbankJsonFormatterTests : FormatterTestBase<NerdbankJsonFormatter>
{
    public NerdbankJsonFormatterTests(ITestOutputHelper logger)
        : base(logger)
    {
    }

    [Fact]
    public void PositionalAndNamedArguments()
    {
        JsonRpcRequest positional = this.Roundtrip(new JsonRpcRequest
        {
            RequestId = new RequestId(5),
            Method = "test",
            ArgumentsList = [5, "hello", new CustomType { Age = 8 }],
        });
        Assert.Equal(new RequestId(5), positional.RequestId);
        Assert.Equal(3, positional.ArgumentCount);
        Assert.True(positional.TryGetArgumentByNameOrIndex(null, 0, typeof(int), out object? number));
        Assert.Equal(5, number);
        Assert.True(positional.TryGetArgumentByNameOrIndex(null, 2, typeof(CustomType), out object? custom));
        Assert.Equal(8, ((CustomType)custom!).Age);

        JsonRpcRequest named = this.Roundtrip(new JsonRpcRequest
        {
            Method = "test",
            NamedArguments = new Dictionary<string, object?> { ["value"] = new CustomType { Age = 9 }, ["empty"] = null },
        });
        Assert.True(named.ArgumentsAreNamed);
        Assert.Equal(2, named.ArgumentCount);
        Assert.True(named.TryGetArgumentByNameOrIndex("value", -1, typeof(CustomType), out custom));
        Assert.Equal(9, ((CustomType)custom!).Age);
        Assert.True(named.TryGetArgumentByNameOrIndex("empty", -1, typeof(string), out object? empty));
        Assert.Null(empty);
    }

    [Fact]
    public void ResultsAndErrors()
    {
        JsonRpcResult result = this.Roundtrip(new JsonRpcResult
        {
            RequestId = new RequestId("request"),
            Result = new CustomType { Age = 7 },
        });
        Assert.Equal(new RequestId("request"), result.RequestId);
        Assert.Equal(7, result.GetResult<CustomType>().Age);

        JsonRpcError error = this.Roundtrip(new JsonRpcError
        {
            RequestId = RequestId.Null,
            Error = new JsonRpcError.ErrorDetail
            {
                Code = JsonRpcErrorCode.InvocationError,
                Message = "oops",
                Data = new CustomType { Age = 15 },
            },
        });
        Assert.Equal(RequestId.Null, error.RequestId);
        Assert.Equal(JsonRpcErrorCode.InvocationError, error.Error!.Code);
        Assert.Equal("oops", error.Error.Message);
        Assert.Equal(15, error.Error.GetData<CustomType>().Age);
    }

    [Fact]
    public void EmitsJsonRpcEnvelope()
    {
        using Sequence<byte> sequence = new();
        this.Formatter.Serialize(sequence, new JsonRpcRequest
        {
            RequestId = new RequestId(1),
            Method = "example",
            NamedArguments = new Dictionary<string, object?> { ["value"] = 2, ["text"] = "hi" },
        });

        using JsonDocument json = JsonDocument.Parse(sequence);
        Assert.Equal("2.0", json.RootElement.GetProperty("jsonrpc").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("id").GetInt64());
        Assert.Equal(2, json.RootElement.GetProperty("params").GetProperty("value").GetInt32());
        Assert.Equal("hi", json.RootElement.GetProperty("params").GetProperty("text").GetString());
    }

    [Fact]
    public void CancellationRequestIdRoundTrips()
    {
        JsonRpcRequest request = this.Roundtrip(new JsonRpcRequest
        {
            Method = "$/cancelRequest",
            ArgumentsList = [new RequestId("cancel-me")],
        });
        Assert.True(request.TryGetArgumentByNameOrIndex(null, 0, typeof(RequestId), out object? id));
        Assert.Equal(new RequestId("cancel-me"), id);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","method":"test","params":[{"age":8}],"result":"custom","extra":true}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"result":{"age":8},"extra":true}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"error":{"code":-32603,"message":"oops","data":{"age":8}},"traceparent":"custom","extra":true}""")]
    public void IncomingMessagesCanBeRelayed(string json)
    {
        JsonRpcMessage incoming = this.Formatter.Deserialize(new System.Buffers.ReadOnlySequence<byte>(System.Text.Encoding.UTF8.GetBytes(json)));
        using Sequence<byte> sequence = new();
        this.Formatter.Serialize(sequence, incoming);
        using JsonDocument relayed = JsonDocument.Parse(sequence);
        using JsonDocument original = JsonDocument.Parse(json);
        Assert.True(JsonElement.DeepEquals(original.RootElement, relayed.RootElement));
    }

    [Fact]
    public void HonorsUserDataSerializer()
    {
        this.Formatter = new NerdbankJsonFormatter
        {
            TypeShapeProvider = Witness.GeneratedTypeShapeProvider,
            UserDataSerializer = NerdbankJsonFormatter.DefaultSerializer with
            {
                Converters = new ConverterCollection([new CustomConverter()]),
            },
        };

        JsonRpcResult result = this.Roundtrip(new JsonRpcResult { RequestId = new RequestId(1), Result = new CustomType { Age = 12 } });
        Assert.Equal(12, result.GetResult<CustomType>().Age);
    }

    [Fact]
    public void MissingTypeShapeDoesNotUseReflection()
    {
        using Sequence<byte> sequence = new();
        JsonException ex = Assert.Throws<JsonException>(() => this.Formatter.Serialize(sequence, new JsonRpcRequest
        {
            Method = "example",
            ArgumentsList = [new UnregisteredType()],
        }));
        Assert.IsType<NotSupportedException>(ex.InnerException);
    }

    [Fact]
    public void OnlyUtf8IsSupported()
    {
        Assert.Throws<NotSupportedException>(() => this.Formatter.Encoding = System.Text.Encoding.Unicode);
        Assert.Throws<NotSupportedException>(() => this.Formatter.Deserialize(default, System.Text.Encoding.Unicode));
    }

    [Fact]
    public async Task BasicJsonRpc()
    {
        (Stream clientStream, Stream serverStream) = FullDuplexStream.CreatePair();
        using var clientRpc = new JsonRpc(new HeaderDelimitedMessageHandler(clientStream, this.CreateFormatter()));
        using var serverRpc = new JsonRpc(new HeaderDelimitedMessageHandler(serverStream, this.CreateFormatter()), new Server());
        clientRpc.StartListening();
        serverRpc.StartListening();

        int result = await clientRpc.InvokeAsync<int>(nameof(Server.Add), 3, 5).WithCancellation(this.TimeoutToken);
        Assert.Equal(8, result);
        await clientRpc.InvokeAsync(nameof(Server.Ping)).WithCancellation(this.TimeoutToken);
        RemoteInvocationException exception = await Assert.ThrowsAnyAsync<RemoteInvocationException>(
            () => clientRpc.InvokeAsync(nameof(Server.Fail))).WithCancellation(this.TimeoutToken);
        Assert.Equal((int)JsonRpcErrorCode.InvocationError, exception.ErrorCode);
        Assert.IsType<CommonErrorData>(exception.ErrorData);
    }

    protected override NerdbankJsonFormatter CreateFormatter() => new() { TypeShapeProvider = Witness.GeneratedTypeShapeProvider };

    [GenerateShapeFor<CustomType>]
    private partial class Witness;

    private sealed class Server
    {
        public int Add(int a, int b) => a + b;

        public void Ping()
        {
        }

        public void Fail() => throw new InvalidOperationException("failure");
    }

    private sealed class CustomConverter : JsonConverter<CustomType>
    {
        public override CustomType Read(ref JsonReader reader, SerializationContext context) => new() { Age = int.Parse(reader.ReadRequiredString(), System.Globalization.CultureInfo.InvariantCulture) };

        public override void Write(ref JsonWriter writer, CustomType? value, SerializationContext context) => writer.WriteStringValue(value?.Age.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class UnregisteredType;
}
