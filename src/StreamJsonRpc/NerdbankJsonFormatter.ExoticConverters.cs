// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

#pragma warning disable CA1812 // Avoid uninstantiated internal classes

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Nerdbank.Json;
using PolyType;
using PolyType.Abstractions;
using StreamJsonRpc.Reflection;

[assembly: TypeShapeExtension(typeof(IProgress<>), AssociatedTypes = [typeof(StreamJsonRpc.NerdbankJsonFormatter.ProgressConverter<>)], Requirements = TypeShapeRequirements.Constructor)]
[assembly: TypeShapeExtension(typeof(IAsyncEnumerable<>), AssociatedTypes = [typeof(StreamJsonRpc.NerdbankJsonFormatter.AsyncEnumerableConverter<>)], Requirements = TypeShapeRequirements.Constructor)]

namespace StreamJsonRpc;

/// <summary>
/// Contains converters for RPC types that require formatter state or RPC context.
/// </summary>
public partial class NerdbankJsonFormatter
{
    /// <summary>
    /// Converts associated type shapes into formatter-scoped converters.
    /// </summary>
    private static JsonConverter ActivateAssociatedType(ITypeShape shape, Type associatedType, NerdbankJsonFormatter formatter)
    {
        IObjectTypeShape? associatedShape = (IObjectTypeShape?)shape.GetAssociatedTypeShape(associatedType);
        Func<NerdbankJsonFormatter, JsonConverter>? constructor = (Func<NerdbankJsonFormatter, JsonConverter>?)associatedShape?.Constructor?.Accept(FormatterConstructorVisitor.Instance);
        return constructor?.Invoke(formatter)
            ?? throw new InvalidOperationException($"Missing associated type from {shape.Type.FullName} to {associatedType.FullName}.");
    }

    private class ConverterFactory : IJsonConverterFactory, ITypeShapeFunc
    {
        private readonly NerdbankJsonFormatter formatter;

        internal ConverterFactory(NerdbankJsonFormatter formatter) => this.formatter = formatter;

        public JsonConverter? CreateConverter(
            Type type,
            ITypeShape? shape,
            in JsonConverterFactoryContext context)
        {
            if (shape is null ||
                !(MessageFormatterProgressTracker.CanDeserialize(type) ||
                  MessageFormatterProgressTracker.CanSerialize(type) ||
                  TrackerHelpers.IsIAsyncEnumerable(type) ||
                  TrackerHelpers.FindIAsyncEnumerableInterfaceImplementedBy(type) is not null ||
                  typeof(Exception).IsAssignableFrom(type) ||
                  MessageFormatterRpcMarshaledContextTracker.TryGetMarshalOptionsForType(shape, DefaultRpcMarshalableProxyOptions, out _, out _, out _)))
            {
                return null;
            }

            return (JsonConverter?)shape.Invoke(this, this.formatter);
        }

        object? ITypeShapeFunc.Invoke<T>(ITypeShape<T> shape, object? state)
        {
            Type type = typeof(T);
            if (MessageFormatterProgressTracker.CanDeserialize(type))
            {
                return ActivateAssociatedType(shape, typeof(ProgressConverter<>), this.formatter);
            }

            if (MessageFormatterProgressTracker.CanSerialize(type))
            {
                return new ProgressValueConverter<T>(this.formatter);
            }

            if (TrackerHelpers.IsIAsyncEnumerable(type))
            {
                return ActivateAssociatedType(shape, typeof(AsyncEnumerableConverter<>), this.formatter);
            }

            if (typeof(Exception).IsAssignableFrom(type))
            {
                return new ExceptionConverter<T>(this.formatter);
            }

            if (TryGetMarshalOptionsForType(
                shape,
                out JsonRpcProxyOptions? proxyOptions,
                out JsonRpcTargetOptions? targetOptions,
                out RpcMarshalableAttribute? attribute))
            {
                return new RpcMarshalableConverter<T>(this.formatter, shape, proxyOptions, targetOptions, attribute);
            }

            if (TrackerHelpers.FindIAsyncEnumerableInterfaceImplementedBy(type) is not null)
            {
                throw new NotSupportedException($"Type '{type.FullName}' must be declared as its RPC interface type to be marshaled.");
            }

            return null;
        }

        private static bool TryGetMarshalOptionsForType(
            ITypeShape shape,
            [NotNullWhen(true)] out JsonRpcProxyOptions? proxyOptions,
            [NotNullWhen(true)] out JsonRpcTargetOptions? targetOptions,
            [NotNullWhen(true)] out RpcMarshalableAttribute? attribute)
        {
#if NET
            if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            {
                return MessageFormatterRpcMarshaledContextTracker.TryGetMarshalOptionsForType(shape, DefaultRpcMarshalableProxyOptions, out proxyOptions, out targetOptions, out attribute);
            }
#endif
            // Reflection-based validation is only used when dynamic code is available.
#pragma warning disable IL2072 // The type's public members are needed only in the dynamic-code path.
            return MessageFormatterRpcMarshaledContextTracker.TryGetMarshalOptionsForType(shape.Type, DefaultRpcMarshalableProxyOptions, out proxyOptions, out targetOptions, out attribute);
#pragma warning restore IL2072
        }
    }

    private sealed class ProgressValueConverter<TValue> : JsonConverter<TValue>
    {
        private readonly NerdbankJsonFormatter formatter;

        internal ProgressValueConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

        public override TValue? Read(ref JsonReader reader, SerializationContext context)
        {
            if (reader.TryReadNull())
            {
                return default;
            }

            throw new NotSupportedException($"Progress values must be declared as their {typeof(IProgress<>).Name} interface type when deserializing.");
        }

        public override void Write(ref JsonWriter writer, TValue? value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteNumberValue(this.formatter.FormatterProgressTracker.GetTokenForProgress(value));
        }
    }

    /// <summary>
    /// Converts an <see cref="IProgress{T}"/> value to and from its JSON-RPC progress token.
    /// </summary>
    /// <typeparam name="T">The reported value type.</typeparam>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class ProgressConverter<T> : JsonConverter<IProgress<T>>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ProgressConverter{T}"/> class.
        /// </summary>
        /// <param name="formatter">The formatter that owns the RPC context.</param>
        public ProgressConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

        private readonly NerdbankJsonFormatter formatter;

        /// <inheritdoc/>
        public override IProgress<T>? Read(ref JsonReader reader, SerializationContext context)
        {
            if (reader.TryReadNull())
            {
                return null;
            }

            object token = ReadToken(ref reader);
            Assumes.NotNull(this.formatter.JsonRpc);
            bool requiresNamedArguments = this.formatter.ApplicableMethodAttributeOnDeserializingMethod?.ClientRequiresNamedArguments is true;
            return this.formatter.FormatterProgressTracker.CreateProgress<T>(this.formatter.JsonRpc, token, requiresNamedArguments);
        }

        /// <inheritdoc/>
        public override void Write(ref JsonWriter writer, IProgress<T>? value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteNumberValue(this.formatter.FormatterProgressTracker.GetTokenForProgress(value));
        }

        private static object ReadToken(ref JsonReader reader)
        {
            JsonReader peek = reader.CreatePeekReader();
            try
            {
                long number = long.Parse(peek.ReadNumberToken(), NumberStyles.Integer, CultureInfo.InvariantCulture);
                reader = peek;
                return number;
            }
            catch (FormatException)
            {
                // Not a number token; fall through to try a string.
            }

            try
            {
                peek = reader.CreatePeekReader();
                string value = peek.ReadRequiredString();
                reader = peek;
                return value;
            }
            catch (FormatException)
            {
                throw new JsonException("A progress token must be a number or string.");
            }
        }
    }

    /// <summary>
    /// Converts an <see cref="IAsyncEnumerable{T}"/> value to and from its JSON-RPC stream token.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class AsyncEnumerableConverter<T> : JsonConverter<IAsyncEnumerable<T>>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="AsyncEnumerableConverter{T}"/> class.
        /// </summary>
        /// <param name="formatter">The formatter that owns the RPC context.</param>
        public AsyncEnumerableConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

        private readonly NerdbankJsonFormatter formatter;

        /// <inheritdoc/>
        public override IAsyncEnumerable<T>? Read(ref JsonReader reader, SerializationContext context)
        {
            if (reader.TryReadNull())
            {
                return null;
            }

            NerdbankJsonFormatter formatter = this.formatter;
            object? token = null;
            IReadOnlyList<T>? prefetchedItems = null;

            // Walk the wrapper object directly with JsonReader rather than materializing a JsonDocument.
            reader.ReadStartObject();
            bool first = true;
            while (!reader.TryReadEndObject())
            {
                if (!first)
                {
                    reader.ReadValueSeparator();
                }

                first = false;

                string propertyName = reader.ReadRequiredString();
                reader.ReadNameSeparator();

                if (propertyName == MessageFormatterEnumerableTracker.TokenPropertyName)
                {
                    token = ReadEnumerableToken(ref reader);
                }
                else if (propertyName == MessageFormatterEnumerableTracker.ValuesPropertyName)
                {
                    byte[] json = Utf8.GetBytes(reader.ReadRawValue());
                    JsonReader valuesReader = new(json, formatter.UserDataSerializer.AllowTrailingCommas, formatter.UserDataSerializer.ReadCommentHandling);
                    prefetchedItems = (IReadOnlyList<T>?)formatter.UserDataSerializer.DeserializeObject(
                        ref valuesReader,
                        formatter.GetShape(typeof(IReadOnlyList<T>)),
                        context.CancellationToken);
                    valuesReader.EnsureFullyConsumed();
                }
                else
                {
                    reader.SkipValue();
                }
            }

            return formatter.EnumerableTracker.CreateEnumerableProxy(token, prefetchedItems);
        }

        /// <inheritdoc/>
        public override void Write(ref JsonWriter writer, IAsyncEnumerable<T>? value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            NerdbankJsonFormatter formatter = this.formatter;
            (IReadOnlyList<T> elements, bool finished) = value.TearOffPrefetchedElements();
            long token = formatter.EnumerableTracker.GetToken(value);
            writer.WriteStartObject();
            int propertyCount = 0;
            if (!finished)
            {
                writer.WritePropertyName(MessageFormatterEnumerableTracker.TokenPropertyName);
                writer.WriteNumberValue(token);
                propertyCount++;
            }

            if (elements.Count > 0)
            {
                if (propertyCount > 0)
                {
                    writer.WriteValueSeparator();
                }

                writer.WritePropertyName(MessageFormatterEnumerableTracker.ValuesPropertyName);
                formatter.UserDataSerializer.SerializeObject(
                    ref writer,
                    elements,
                    formatter.GetShape(typeof(IReadOnlyList<T>)),
                    context.CancellationToken);
            }

            writer.WriteEndObject();
        }

        private static object? ReadEnumerableToken(ref JsonReader reader)
        {
            if (reader.TryReadNull())
            {
                return null;
            }

            JsonReader peek = reader.CreatePeekReader();
            try
            {
                long number = long.Parse(peek.ReadNumberToken(), NumberStyles.Integer, CultureInfo.InvariantCulture);
                reader = peek;
                return number;
            }
            catch (FormatException)
            {
                // Not a number token; fall through to try a string.
            }

            try
            {
                peek = reader.CreatePeekReader();
                string value = peek.ReadRequiredString();
                reader = peek;
                return value;
            }
            catch (FormatException)
            {
                throw new JsonException("An async enumerable token must be a number or string.");
            }
        }
    }

    private class RpcMarshalableConverter<T>(
        NerdbankJsonFormatter formatter,
        ITypeShape<T> shape,
        JsonRpcProxyOptions proxyOptions,
        JsonRpcTargetOptions targetOptions,
        RpcMarshalableAttribute rpcMarshalableAttribute) : JsonConverter<T>
    {
        /// <inheritdoc/>
        public override T? Read(ref JsonReader reader, SerializationContext context)
        {
            if (reader.TryReadNull())
            {
                return default;
            }

            JsonReader tokenReader = new(Utf8.GetBytes(reader.ReadRawValue()), formatter.UserDataSerializer.AllowTrailingCommas, formatter.UserDataSerializer.ReadCommentHandling);
            MessageFormatterRpcMarshaledContextTracker.MarshalToken? token = (MessageFormatterRpcMarshaledContextTracker.MarshalToken?)formatter.UserDataSerializer.DeserializeObject(
                ref tokenReader,
                formatter.GetShape(typeof(MessageFormatterRpcMarshaledContextTracker.MarshalToken?)),
                context.CancellationToken);
            tokenReader.EnsureFullyConsumed();
            return token.HasValue
                ? (T?)formatter.RpcMarshaledContextTracker.GetObject(typeof(T), token, proxyOptions, shape)
                : default;
        }

        /// <inheritdoc/>
        public override void Write(ref JsonWriter writer, T? value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            RpcTargetMetadata targetMetadata = RpcTargetMetadata.FromShape(shape);
            MessageFormatterRpcMarshaledContextTracker.MarshalToken token = formatter.RpcMarshaledContextTracker.GetToken(value, targetOptions, targetMetadata, rpcMarshalableAttribute);
            formatter.UserDataSerializer.SerializeObject(
                ref writer,
                token,
                formatter.GetShape(typeof(MessageFormatterRpcMarshaledContextTracker.MarshalToken)),
                context.CancellationToken);
        }
    }

    private sealed class FormatterConstructorVisitor : TypeShapeVisitor
    {
        internal static readonly FormatterConstructorVisitor Instance = new();

        public override object? VisitConstructor<TDeclaringType, TArgumentState>(IConstructorShape<TDeclaringType, TArgumentState> constructorShape, object? state = null)
        {
            if (constructorShape.Parameters.Count != 1 || constructorShape.Parameters[0].ParameterType.Type != typeof(NerdbankJsonFormatter))
            {
                throw new InvalidOperationException("Unexpected converter constructor parameter types.");
            }

            Func<TArgumentState> argumentStateConstructor = constructorShape.GetArgumentStateConstructor();
            Constructor<TArgumentState, TDeclaringType> constructor = constructorShape.GetParameterizedConstructor();
            Setter<TArgumentState, NerdbankJsonFormatter> setter = (Setter<TArgumentState, NerdbankJsonFormatter>)constructorShape.Parameters[0].Accept(this)!;
            Func<NerdbankJsonFormatter, TDeclaringType> factory = formatter =>
            {
                TArgumentState argumentState = argumentStateConstructor();
                setter(ref argumentState, formatter);
                return constructor(ref argumentState);
            };
            return factory;
        }

        public override object? VisitParameter<TArgumentState, TParameterType>(IParameterShape<TArgumentState, TParameterType> parameterShape, object? state = null)
            => parameterShape.GetSetter();
    }
}
