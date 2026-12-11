// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using Nerdbank.Json;
using Nerdbank.Streams;
using PolyType;
using StreamJsonRpc.Protocol;
using StreamJsonRpc.Reflection;
using JsonReader = Nerdbank.Json.JsonReader;
using JsonSerializer = Nerdbank.Json.JsonSerializer;
using JsonValueKind = System.Text.Json.JsonValueKind;
using JsonWriter = Nerdbank.Json.JsonWriter;

namespace StreamJsonRpc;

/// <summary>
/// Serializes JSON-RPC messages as UTF-8 JSON using Nerdbank.Json for user data.
/// </summary>
/// <remarks>
/// A generated <see cref="TypeShapeProvider"/> is required for application data. RPC-marshalable values
/// may require dynamic proxy generation when a matching source-generated proxy is unavailable.
/// </remarks>
public partial class NerdbankJsonFormatter : FormatterBase, IJsonRpcMessageTextFormatter, IJsonRpcMessageFactory, IJsonRpcFormatterTracingCallbacks
{
    /// <summary>
    /// Gets a starting serializer for user data. Base customized serializers on this value.
    /// </summary>
    public static readonly JsonSerializer DefaultSerializer = new();

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonRpcProxyOptions DefaultRpcMarshalableProxyOptions = new JsonRpcProxyOptions(JsonRpcProxyOptions.Default) { IsFrozen = true };

    private readonly ThreadLocal<int> exceptionRecursionCounter = new();
    private JsonSerializer userDataSerializer;

    /// <summary>
    /// Initializes a new instance of the <see cref="NerdbankJsonFormatter"/> class.
    /// </summary>
    public NerdbankJsonFormatter() => this.userDataSerializer = this.ConfigureSerializer(DefaultSerializer);

    /// <summary>
    /// Gets the generated type shapes for application data.
    /// </summary>
    public required ITypeShapeProvider TypeShapeProvider { get; init; }

    /// <summary>
    /// Gets the serializer used for request arguments, results, error data, and top-level properties.
    /// </summary>
    public JsonSerializer UserDataSerializer
    {
        get => this.userDataSerializer;
        init => this.userDataSerializer = this.ConfigureSerializer(Requires.NotNull(value));
    }

    /// <inheritdoc/>
    public Encoding Encoding
    {
        get => Utf8;
        set => throw new NotSupportedException("Only UTF-8 is supported.");
    }

    private static RequestId ReadId(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => new RequestId(element.GetInt64()),
        JsonValueKind.String => new RequestId(element.GetString()),
        JsonValueKind.Null => RequestId.Null,
        _ => throw new JsonException("Expected a number, string, or null request id."),
    };

    private static void WriteId(ref JsonWriter writer, RequestId id, ref int propertyCount)
    {
        if (id.IsEmpty)
        {
            return;
        }

        WritePropertyName(ref writer, "id", ref propertyCount);
        WriteRequestIdValue(ref writer, id);
    }

    private static void WritePropertyName(ref JsonWriter writer, string name, ref int propertyCount)
    {
        if (propertyCount++ > 0)
        {
            writer.WriteValueSeparator();
        }

        writer.WritePropertyName(name);
    }

    private static void WriteRequestIdValue(ref JsonWriter writer, RequestId id)
    {
        if (id.Number is long number)
        {
            writer.WriteNumberValue(number);
        }
        else
        {
            writer.WriteStringValue(id.String);
        }
    }

    /// <inheritdoc/>
    public JsonRpcMessage Deserialize(ReadOnlySequence<byte> contentBuffer) => this.Deserialize(contentBuffer, Utf8);

    /// <inheritdoc/>
    public JsonRpcMessage Deserialize(ReadOnlySequence<byte> contentBuffer, Encoding encoding)
    {
        if (encoding is not UTF8Encoding)
        {
            throw new NotSupportedException("Only UTF-8 is supported.");
        }

        using JsonDocument document = JsonDocument.Parse(contentBuffer);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected a JSON object at the root of the message.");
        }

        RequestId id = root.TryGetProperty("id", out JsonElement idElement) ? ReadId(idElement) : RequestId.NotSpecified;
        JsonRpcMessage message;
        if (root.TryGetProperty("method", out JsonElement method))
        {
            JsonElement? arguments = root.TryGetProperty("params", out JsonElement args) ? args.Clone() : null;
            if (arguments?.ValueKind == JsonValueKind.Null)
            {
                this.TraceNullParamsProtocolViolation();
            }
            else if (arguments is JsonElement { ValueKind: not JsonValueKind.Array and not JsonValueKind.Object })
            {
                throw new JsonException("Expected an array or object for params.");
            }

            message = new Request(this)
            {
                RequestId = id,
                Method = method.GetString(),
                ArgumentsJson = arguments,
                TraceParent = root.TryGetProperty("traceparent", out JsonElement traceParent) ? traceParent.GetString() : null,
                TraceState = root.TryGetProperty("tracestate", out JsonElement traceState) ? traceState.GetString() : null,
            };
        }
        else if (root.TryGetProperty("result", out JsonElement result))
        {
            message = new Result(this) { RequestId = id, ResultJson = result.Clone() };
        }
        else if (root.TryGetProperty("error", out JsonElement error))
        {
            message = new Error(this)
            {
                RequestId = id,
                Error = new Error.Detail(this)
                {
                    Code = (JsonRpcErrorCode)error.GetProperty("code").GetInt64(),
                    Message = error.GetProperty("message").GetString(),
                    DataJson = error.TryGetProperty("data", out JsonElement data) ? data.Clone() : null,
                },
            };
        }
        else
        {
            throw new JsonException("Expected a request, result, or error message.");
        }

        message.Version = root.TryGetProperty("jsonrpc", out JsonElement version) ? version.GetString() ?? throw new JsonException("Null protocol version.") : "1.0";
        if (message is IMessageWithTopLevelPropertyBag withProperties)
        {
            string messageKind = message switch
            {
                Protocol.JsonRpcRequest => "method",
                Protocol.JsonRpcResult => "result",
                Protocol.JsonRpcError => "error",
                _ => throw new InvalidOperationException("Unexpected message type."),
            };
            withProperties.TopLevelPropertyBag = new PropertyBag(this, root.Clone(), messageKind);
        }

        IJsonRpcTracingCallbacks? tracingCallbacks = this.JsonRpc;
        tracingCallbacks?.OnMessageDeserialized(message, root);
        this.TryHandleSpecialIncomingMessage(message);
        return message;
    }

    /// <inheritdoc/>
    public void Serialize(IBufferWriter<byte> bufferWriter, JsonRpcMessage message)
    {
        Requires.NotNull(bufferWriter);
        Requires.NotNull(message);

        using (this.TrackSerialization(message))
        {
            JsonWriter writer = new(bufferWriter);
            writer.WriteStartObject();
            int propertyCount = 0;
            if (message.Version != "1.0")
            {
                WritePropertyName(ref writer, "jsonrpc", ref propertyCount);
                writer.WriteStringValue(message.Version);
            }

            switch (message)
            {
                case Protocol.JsonRpcRequest request:
                    WriteId(ref writer, request.RequestId, ref propertyCount);
                    WritePropertyName(ref writer, "method", ref propertyCount);
                    writer.WriteStringValue(request.Method);
                    if (request.ArgumentsList is not null)
                    {
                        WritePropertyName(ref writer, "params", ref propertyCount);
                        writer.WriteStartArray();
                        for (int i = 0; i < request.ArgumentsList.Count; i++)
                        {
                            if (i > 0)
                            {
                                writer.WriteValueSeparator();
                            }

                            this.WriteValue(ref writer, request.ArgumentsList[i], request.ArgumentListDeclaredTypes?[i]);
                        }

                        writer.WriteEndArray();
                    }
                    else if (request.NamedArguments is not null)
                    {
                        WritePropertyName(ref writer, "params", ref propertyCount);
                        writer.WriteStartObject();
                        int argumentCount = 0;
                        foreach (KeyValuePair<string, object?> argument in request.NamedArguments)
                        {
                            WritePropertyName(ref writer, argument.Key, ref argumentCount);
                            this.WriteValue(ref writer, argument.Value, request.NamedArgumentDeclaredTypes?[argument.Key]);
                        }

                        writer.WriteEndObject();
                    }
                    else if (request.Arguments is not null)
                    {
                        WritePropertyName(ref writer, "params", ref propertyCount);
                        this.WriteValue(ref writer, request.Arguments, null);
                    }
                    else if (request is Request { ArgumentsJson: JsonElement arguments })
                    {
                        WritePropertyName(ref writer, "params", ref propertyCount);
                        writer.WriteRawValue(arguments.GetRawText());
                    }

                    if (request.TraceParent is not null)
                    {
                        WritePropertyName(ref writer, "traceparent", ref propertyCount);
                        writer.WriteStringValue(request.TraceParent);
                    }

                    if (request.TraceState is not null)
                    {
                        WritePropertyName(ref writer, "tracestate", ref propertyCount);
                        writer.WriteStringValue(request.TraceState);
                    }

                    break;
                case Protocol.JsonRpcResult result:
                    WriteId(ref writer, result.RequestId, ref propertyCount);
                    WritePropertyName(ref writer, "result", ref propertyCount);
                    if (result is Result { ResultJson: JsonElement resultJson })
                    {
                        writer.WriteRawValue(resultJson.GetRawText());
                    }
                    else
                    {
                        this.WriteValue(ref writer, result.Result, result.ResultDeclaredType);
                    }

                    break;
                case Protocol.JsonRpcError error:
                    WriteId(ref writer, error.RequestId, ref propertyCount);
                    Protocol.JsonRpcError.ErrorDetail detail = error.Error ?? throw new ArgumentException("Error detail is required.", nameof(message));
                    WritePropertyName(ref writer, "error", ref propertyCount);
                    writer.WriteStartObject();
                    int detailPropertyCount = 0;
                    WritePropertyName(ref writer, "code", ref detailPropertyCount);
                    writer.WriteNumberValue((int)detail.Code);
                    WritePropertyName(ref writer, "message", ref detailPropertyCount);
                    writer.WriteStringValue(detail.Message);
                    if (detail.Data is not null)
                    {
                        WritePropertyName(ref writer, "data", ref detailPropertyCount);
                        this.WriteValue(ref writer, detail.Data, null);
                    }
                    else if (detail is Error.Detail { DataJson: JsonElement dataJson })
                    {
                        WritePropertyName(ref writer, "data", ref detailPropertyCount);
                        writer.WriteRawValue(dataJson.GetRawText());
                    }

                    writer.WriteEndObject();
                    break;
                default:
                    throw new ArgumentException("Unknown message type: " + message.GetType().Name, nameof(message));
            }

            if (message is IMessageWithTopLevelPropertyBag { TopLevelPropertyBag: PropertyBag properties })
            {
                properties.Write(ref writer, ref propertyCount);
            }

            writer.WriteEndObject();
            writer.Flush();
        }
    }

    /// <inheritdoc/>
    public object GetJsonText(JsonRpcMessage message) => throw new NotSupportedException();

    /// <inheritdoc/>
    Protocol.JsonRpcRequest IJsonRpcMessageFactory.CreateRequestMessage() => new Request(this);

    /// <inheritdoc/>
    Protocol.JsonRpcResult IJsonRpcMessageFactory.CreateResultMessage() => new Result(this);

    /// <inheritdoc/>
    Protocol.JsonRpcError IJsonRpcMessageFactory.CreateErrorMessage() => new Error(this);

    void IJsonRpcFormatterTracingCallbacks.OnSerializationComplete(JsonRpcMessage message, ReadOnlySequence<byte> encodedMessage)
    {
        IJsonRpcTracingCallbacks? tracingCallbacks = this.JsonRpc;
        tracingCallbacks?.OnMessageSerialized(message, Utf8.GetString(encodedMessage.ToArray()));
    }

    private protected override MessageFormatterRpcMarshaledContextTracker CreateMessageFormatterRpcMarshaledContextTracker(JsonRpc rpc)
    {
#if NET
#pragma warning disable IL3050, IL2026 // Dynamic proxies are selected only where runtime code generation is available.
        ProxyFactory proxyFactory = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? ProxyFactory.Default : ProxyFactory.NoDynamic;
#pragma warning restore IL3050, IL2026
#else
        ProxyFactory proxyFactory = ProxyFactory.Default;
#endif
        return new MessageFormatterRpcMarshaledContextTracker.PolyTypeShape(rpc, proxyFactory, this, this.TypeShapeProvider);
    }

    private JsonSerializer ConfigureSerializer(JsonSerializer serializer)
        => serializer with
        {
            ConverterFactories = [.. serializer.ConverterFactories, new ConverterFactory(this)],
            Converters = new ConverterCollection(
            [
                .. serializer.Converters,
                new PipeConverters.DuplexPipeConverter(this),
                new PipeConverters.PipeReaderConverter(this),
                new PipeConverters.PipeWriterConverter(this),
                new PipeConverters.StreamConverter(this),
            ]),
        };

    private ITypeShape GetShape(Type type)
    {
        type = NormalizeType(type);
        return this.TypeShapeProvider.GetTypeShape(type) ?? Witness.GeneratedTypeShapeProvider.GetTypeShape(type) ?? this.TypeShapeProvider.GetTypeShapeOrThrow(type);
    }

    private void WriteValue(ref JsonWriter writer, object? value, Type? declaredType)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            if (value is RequestId id)
            {
                WriteRequestIdValue(ref writer, id);
                return;
            }

            Type type = declaredType is null || declaredType == typeof(object) || declaredType == typeof(void) ? value.GetType() : declaredType;
            try
            {
                this.userDataSerializer.SerializeObject(ref writer, value, this.GetShape(type));
            }
            catch (Exception ex) when (ex is not JsonException)
            {
                throw new JsonException(ex.Message, ex);
            }
        }
    }

    private object? ReadValue(JsonElement element, Type type)
    {
        if (type == typeof(RequestId))
        {
            return ReadId(element);
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        byte[] utf8 = Utf8.GetBytes(element.GetRawText());
        if (type == typeof(object))
        {
            return this.userDataSerializer.DeserializeJsonValue(utf8.AsMemory());
        }

        JsonReader reader = new(utf8, this.userDataSerializer.AllowTrailingCommas, this.userDataSerializer.ReadCommentHandling);
        object? result;
        try
        {
            result = this.userDataSerializer.DeserializeObject(ref reader, this.GetShape(type));
        }
        catch (Exception ex) when (ex is not JsonException)
        {
            throw new JsonException(ex.Message, ex);
        }

        reader.EnsureFullyConsumed();
        return result;
    }

    private sealed class PropertyBag : TopLevelPropertyBagBase
    {
        private readonly NerdbankJsonFormatter formatter;
        private readonly JsonElement? source;
        private readonly string? messageKind;

        internal PropertyBag(NerdbankJsonFormatter formatter)
            : base(isOutbound: true) => this.formatter = formatter;

        internal PropertyBag(NerdbankJsonFormatter formatter, JsonElement source, string messageKind)
            : base(isOutbound: false)
        {
            this.formatter = formatter;
            this.source = source;
            this.messageKind = messageKind;
        }

        internal void Write(ref JsonWriter writer, ref int propertyCount)
        {
            if (this.source is JsonElement source)
            {
                foreach (JsonProperty property in source.EnumerateObject())
                {
                    bool reserved = this.messageKind switch
                    {
                        "method" => Constants.Request.IsPropertyReserved(property.Name),
                        "result" => Constants.Result.IsPropertyReserved(property.Name),
                        "error" => Constants.Error.IsPropertyReserved(property.Name),
                        _ => throw new InvalidOperationException("Unexpected message type."),
                    };
                    if (!reserved)
                    {
                        WritePropertyName(ref writer, property.Name, ref propertyCount);
                        writer.WriteRawValue(property.Value.GetRawText());
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, (Type DeclaredType, object? Value)> property in this.OutboundProperties)
                {
                    WritePropertyName(ref writer, property.Key, ref propertyCount);
                    this.formatter.WriteValue(ref writer, property.Value.Value, property.Value.DeclaredType);
                }
            }
        }

        protected internal override bool TryGetTopLevelProperty<T>(string name, [MaybeNull] out T value)
        {
            if (this.source is not JsonElement source)
            {
                throw new InvalidOperationException(Resources.InboundMessageOnly);
            }

            if (source.TryGetProperty(name, out JsonElement property))
            {
                value = (T?)this.formatter.ReadValue(property, typeof(T))!;
                return true;
            }

            value = default;
            return false;
        }
    }

    private sealed class Request(NerdbankJsonFormatter formatter) : JsonRpcRequestBase
    {
        public override int ArgumentCount => this.ArgumentsJson is JsonElement value
            ? value.ValueKind switch
            {
                JsonValueKind.Array => value.GetArrayLength(),
                JsonValueKind.Object => value.EnumerateObject().Count(),
                JsonValueKind.Null => 0,
                _ => throw new JsonException("Expected an array or object for params."),
            }
            : base.ArgumentCount;

        public override bool ArgumentsAreNamed => this.ArgumentsJson?.ValueKind == JsonValueKind.Object;

        public override IEnumerable<string>? ArgumentNames => this.ArgumentsAreNamed ? this.ArgumentsJson!.Value.EnumerateObject().Select(p => p.Name) : null;

        internal JsonElement? ArgumentsJson { get; init; }

        public override ArgumentMatchResult TryGetTypedArguments(ReadOnlySpan<ParameterInfo> parameters, Span<object?> typedArguments)
            => this.TryGetTypedArguments(parameters, default, typedArguments, false);

        public override ArgumentMatchResult TryGetTypedArguments(ReadOnlySpan<ParameterInfo> parameters, ReadOnlySpan<string?> parameterNames, Span<object?> typedArguments)
            => this.TryGetTypedArguments(parameters, parameterNames, typedArguments, false);

        public override ArgumentMatchResult TryGetTypedArguments(ReadOnlySpan<ParameterInfo> parameters, ReadOnlySpan<string?> parameterNames, Span<object?> typedArguments, bool allowFlexibleNamedArgumentMatching)
        {
            using (formatter.TrackDeserialization(this, parameters))
            {
                if (parameters.Length == 1 && this.ArgumentsAreNamed && formatter.ApplicableMethodAttributeOnDeserializingMethod?.UseSingleObjectParameterDeserialization is true)
                {
                    typedArguments[0] = formatter.ReadValue(this.ArgumentsJson!.Value, parameters[0].ParameterType);
                    return ArgumentMatchResult.Success;
                }

                return this.TryGetTypedArgumentsCore(parameters, parameterNames, typedArguments, allowFlexibleNamedArgumentMatching);
            }
        }

        public override bool TryGetArgumentByNameOrIndex(string? name, int position, Type? typeHint, out object? value)
        {
            value = null;
            JsonElement? argument = null;
            if (this.ArgumentsJson is JsonElement args)
            {
                if (args.ValueKind == JsonValueKind.Object && name is not null && args.TryGetProperty(name, out JsonElement named))
                {
                    argument = named;
                }
                else if (args.ValueKind == JsonValueKind.Array && position >= 0 && position < args.GetArrayLength())
                {
                    argument = args[position];
                }
            }

            if (argument is null)
            {
                return false;
            }

            using (formatter.TrackDeserialization(this))
            {
                try
                {
                    value = formatter.ReadValue(argument.Value, typeHint ?? typeof(object));
                }
                catch (Exception ex)
                {
                    formatter.JsonRpc?.TraceSource.TraceEvent(TraceEventType.Warning, (int)JsonRpc.TraceEvents.MethodArgumentDeserializationFailure, Resources.FailureDeserializingRpcArgument, name, position, typeHint, ex);
                    throw new RpcArgumentDeserializationException(name, position, typeHint, ex);
                }
            }

            return true;
        }

        protected override TopLevelPropertyBagBase CreateTopLevelPropertyBag() => new PropertyBag(formatter);
    }

    private sealed class Result(NerdbankJsonFormatter formatter) : JsonRpcResultBase
    {
        private Exception? deserializationException;

        internal JsonElement? ResultJson { get; set; }

        public override T GetResult<T>()
        {
            if (this.deserializationException is not null)
            {
                ExceptionDispatchInfo.Capture(this.deserializationException).Throw();
            }

            return this.ResultJson is JsonElement result ? (T)formatter.ReadValue(result, typeof(T))! : (T)this.Result!;
        }

        protected internal override void SetExpectedResultType(Type resultType)
        {
            Verify.Operation(this.ResultJson is not null, "Result is no longer available.");
            try
            {
                using (formatter.TrackDeserialization(this))
                {
                    this.Result = formatter.ReadValue(this.ResultJson.Value, resultType);
                }

                this.ResultJson = null;
            }
            catch (Exception ex)
            {
                this.deserializationException = new JsonException(string.Format(CultureInfo.CurrentCulture, Resources.FailureDeserializingRpcResult, resultType.Name, ex.GetType().Name, ex.Message), ex);
            }
        }

        protected override TopLevelPropertyBagBase CreateTopLevelPropertyBag() => new PropertyBag(formatter);
    }

    private sealed class Error(NerdbankJsonFormatter formatter) : JsonRpcErrorBase
    {
        protected override TopLevelPropertyBagBase CreateTopLevelPropertyBag() => new PropertyBag(formatter);

        internal sealed class Detail(NerdbankJsonFormatter formatter) : Protocol.JsonRpcError.ErrorDetail
        {
            internal JsonElement? DataJson { get; set; }

            public override object? GetData(Type dataType) => this.DataJson is JsonElement data ? formatter.ReadValue(data, dataType) : this.Data;

            protected internal override void SetExpectedDataType(Type dataType)
            {
                if (this.DataJson is JsonElement data)
                {
                    this.Data = formatter.ReadValue(data, dataType);
                    this.DataJson = null;
                }
            }
        }
    }

    [GenerateShapeFor<object>]
    [GenerateShapeFor<string>]
    [GenerateShapeFor<int>]
    [GenerateShapeFor<long>]
    [GenerateShapeFor<CommonErrorData>]
    [GenerateShapeFor<IDisposable>]
    [GenerateShapeFor<Exception>]
    [GenerateShapeFor<System.Collections.IDictionary>]
    [GenerateShapeFor<MessageFormatterRpcMarshaledContextTracker.MarshalToken?>]
    private partial class Witness;
}
