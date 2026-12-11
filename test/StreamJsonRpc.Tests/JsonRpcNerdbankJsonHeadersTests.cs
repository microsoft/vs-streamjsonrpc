// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Json;
using JsonReader = Nerdbank.Json.JsonReader;
using JsonWriter = Nerdbank.Json.JsonWriter;

public class JsonRpcNerdbankJsonHeadersTests(ITestOutputHelper logger) : JsonRpcTests(logger)
{
    protected override Type FormatterExceptionType => typeof(JsonException);

    [Fact]
    public override async Task CanPassExceptionFromServer_ErrorData()
    {
        RemoteInvocationException exception = await Assert.ThrowsAnyAsync<RemoteInvocationException>(
            () => this.clientRpc.InvokeAsync(nameof(Server.MethodThatThrowsUnauthorizedAccessException)));
        Assert.Equal((int)JsonRpcErrorCode.InvocationError, exception.ErrorCode);
        CommonErrorData errorData = Assert.IsType<CommonErrorData>(exception.ErrorData);
        Assert.NotNull(errorData.StackTrace);
        Assert.StrictEqual(COR_E_UNAUTHORIZEDACCESS, errorData.HResult);
    }

    [Fact]
    public override async Task CanPassAndCallPrivateMethodsObjects()
    {
        Foo result = await this.clientRpc.InvokeAsync<Foo>(nameof(Server.MethodThatAcceptsFoo), new Foo { Bar = "bar", Bazz = 1000 });
        Assert.Equal("bar!", result.Bar);
        Assert.Equal(1001, result.Bazz);
    }

    protected override void InitializeFormattersAndHandlers(
        Stream serverStream,
        Stream clientStream,
        out IJsonRpcMessageFormatter serverMessageFormatter,
        out IJsonRpcMessageFormatter clientMessageFormatter,
        out IJsonRpcMessageHandler serverMessageHandler,
        out IJsonRpcMessageHandler clientMessageHandler,
        bool controlledFlushingClient)
    {
        Nerdbank.Json.JsonSerializer serializer = NerdbankJsonFormatter.DefaultSerializer with
        {
            Converters = new ConverterCollection([new TypeThrowsWhenDeserializedConverter(), new CustomSerializedTypeConverter(), new TypeThrowsWhenSerializedConverter()]),
        };

        serverMessageFormatter = new NerdbankJsonFormatter
        {
            TypeShapeProvider = PolyType.SourceGenerator.TypeShapeProvider_StreamJsonRpc_Tests.Default,
            UserDataSerializer = serializer,
        };
        clientMessageFormatter = new NerdbankJsonFormatter
        {
            TypeShapeProvider = PolyType.SourceGenerator.TypeShapeProvider_StreamJsonRpc_Tests.Default,
            UserDataSerializer = serializer,
        };

        serverMessageHandler = new HeaderDelimitedMessageHandler(serverStream, serverStream, serverMessageFormatter);
        clientMessageHandler = controlledFlushingClient
            ? new DelayedFlushingHandler(clientStream, clientMessageFormatter)
            : new HeaderDelimitedMessageHandler(clientStream, clientStream, clientMessageFormatter);
    }

    protected override object[] CreateFormatterIntrinsicParamsObject(string arg) => [];

    private sealed class DelayedFlushingHandler(Stream stream, IJsonRpcMessageFormatter formatter) : HeaderDelimitedMessageHandler(stream, formatter), IControlledFlushHandler
    {
        public AsyncAutoResetEvent FlushEntered { get; } = new();

        public AsyncManualResetEvent AllowFlushAsyncExit { get; } = new();

        protected override async ValueTask FlushAsync(CancellationToken cancellationToken)
        {
            this.FlushEntered.Set();
            await this.AllowFlushAsyncExit.WaitAsync(CancellationToken.None);
            await base.FlushAsync(cancellationToken);
        }
    }

    private sealed class TypeThrowsWhenDeserializedConverter : JsonConverter<TypeThrowsWhenDeserialized>
    {
        public override TypeThrowsWhenDeserialized? Read(ref JsonReader reader, SerializationContext context) => throw CreateExceptionToBeThrownByDeserializer();

        public override void Write(ref JsonWriter writer, TypeThrowsWhenDeserialized? value, SerializationContext context)
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
        }
    }

    private sealed class CustomSerializedTypeConverter : JsonConverter<CustomSerializedType>
    {
        public override CustomSerializedType? Read(ref JsonReader reader, SerializationContext context) => new() { Value = reader.ReadString() };

        public override void Write(ref JsonWriter writer, CustomSerializedType? value, SerializationContext context) => writer.WriteStringValue(value?.Value);
    }

    private sealed class TypeThrowsWhenSerializedConverter : JsonConverter<TypeThrowsWhenSerialized>
    {
        public override TypeThrowsWhenSerialized? Read(ref JsonReader reader, SerializationContext context) => throw new JsonException("Unexpected deserialization.");

        public override void Write(ref JsonWriter writer, TypeThrowsWhenSerialized? value, SerializationContext context) => throw new JsonException("Can't touch this.");
    }
}
