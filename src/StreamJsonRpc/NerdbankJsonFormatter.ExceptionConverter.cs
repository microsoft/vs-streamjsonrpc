// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Collections;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nerdbank.Json;
using StreamJsonRpc.Reflection;
using JsonValueKind = System.Text.Json.JsonValueKind;

namespace StreamJsonRpc;

/// <summary>
/// Contains exception serialization support for the formatter.
/// </summary>
public partial class NerdbankJsonFormatter
{
    /// <summary>
    /// Converts exception values using StreamJsonRpc's exception serialization policy.
    /// </summary>
    private sealed class ExceptionConverter<T> : JsonConverter<T>
    {
        private readonly NerdbankJsonFormatter formatter;

        internal ExceptionConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

        public override T? Read(ref JsonReader reader, SerializationContext context)
        {
            if (reader.TryReadNull())
            {
                return default;
            }

            NerdbankJsonFormatter formatter = this.formatter;
            Assumes.NotNull(formatter.JsonRpc);
            formatter.exceptionRecursionCounter.Value++;
            try
            {
                if (formatter.exceptionRecursionCounter.Value > formatter.JsonRpc.ExceptionOptions.RecursionLimit)
                {
                    reader.SkipValue();
                    return default;
                }

                var info = new SerializationInfo(typeof(T), new JsonFormatterConverter(formatter));

                // Walk the object directly with JsonReader rather than materializing a JsonDocument
                // and re-serializing/re-parsing each property's raw text.
                try
                {
                    reader.ReadStartObject();
                }
                catch (FormatException ex)
                {
                    throw new JsonException("Expected an exception object.", ex);
                }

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
                    info.AddSafeValue(propertyName, reader.TryReadNull() ? null : JsonNode.Parse(reader.ReadRawValue()));
                }

                return (T?)(object?)ExceptionSerializationHelpers.Deserialize<Exception>(formatter.JsonRpc, info, formatter.JsonRpc, formatter.JsonRpc.TraceSource);
            }
            finally
            {
                formatter.exceptionRecursionCounter.Value--;
            }
        }

        public override void Write(ref JsonWriter writer, T? value, SerializationContext context)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            NerdbankJsonFormatter formatter = this.formatter;
            formatter.exceptionRecursionCounter.Value++;
            try
            {
                if (formatter.exceptionRecursionCounter.Value > formatter.JsonRpc?.ExceptionOptions.RecursionLimit)
                {
                    writer.WriteNullValue();
                    return;
                }

                var info = new SerializationInfo(value.GetType(), new JsonFormatterConverter(formatter));
                ExceptionSerializationHelpers.Serialize((Exception)(object)value, info);
                writer.WriteStartObject();
                int count = 0;
                foreach (SerializationEntry element in info.GetSafeMembers())
                {
                    if (count++ > 0)
                    {
                        writer.WriteValueSeparator();
                    }

                    writer.WritePropertyName(element.Name);
                    if (element.Value is null)
                    {
                        writer.WriteNullValue();
                    }
                    else if (element.ObjectType == typeof(IDictionary))
                    {
                        WriteExceptionData(ref writer, (IDictionary)element.Value, formatter, context.CancellationToken);
                    }
                    else
                    {
                        Type declaredType = element.ObjectType == typeof(object) ? element.Value.GetType() : element.ObjectType;
                        formatter.UserDataSerializer.SerializeObject(
                            ref writer,
                            element.Value,
                            formatter.GetShape(NormalizeType(declaredType)),
                            context.CancellationToken);
                    }
                }

                writer.WriteEndObject();
            }
            catch (Exception ex) when (ex is not JsonException)
            {
                throw new JsonException(ex.Message, ex);
            }
            finally
            {
                formatter.exceptionRecursionCounter.Value--;
            }
        }

        private static void WriteExceptionData(ref JsonWriter writer, IDictionary data, NerdbankJsonFormatter formatter, CancellationToken cancellationToken)
        {
            writer.WriteStartObject();
            int count = 0;
            foreach (DictionaryEntry entry in data)
            {
                if (entry.Key is not string key)
                {
                    throw new JsonException("Exception data can only be serialized when all keys are strings.");
                }

                if (count++ > 0)
                {
                    writer.WriteValueSeparator();
                }

                writer.WritePropertyName(key);
                if (entry.Value is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    Type valueType = NormalizeType(entry.Value.GetType());
                    formatter.UserDataSerializer.SerializeObject(
                        ref writer,
                        entry.Value,
                        formatter.GetShape(valueType),
                        cancellationToken);
                }
            }

            writer.WriteEndObject();
        }
    }

    private sealed class JsonFormatterConverter(NerdbankJsonFormatter formatter) : IFormatterConverter
    {
        public object Convert(object value, Type type)
        {
            if (type == typeof(System.Collections.IDictionary))
            {
                return value is JsonNode dictionaryNode ? DeserializeExceptionData(dictionaryNode) : null!;
            }

            if (value is JsonNode jsonNode)
            {
                string raw = jsonNode.ToJsonString();
                byte[] utf8 = Utf8.GetBytes(raw);
                JsonReader reader = new(utf8, formatter.UserDataSerializer.AllowTrailingCommas, formatter.UserDataSerializer.ReadCommentHandling);
                object? result = formatter.UserDataSerializer.DeserializeObject(ref reader, formatter.GetShape(NormalizeType(type)));
                reader.EnsureFullyConsumed();
                return result!;
            }

            return System.Convert.ChangeType(value, type, CultureInfo.InvariantCulture)!;
        }

        public object Convert(object value, TypeCode typeCode)
        {
            Type targetType = typeCode switch
            {
                TypeCode.Boolean => typeof(bool),
                TypeCode.Byte => typeof(byte),
                TypeCode.Char => typeof(char),
                TypeCode.DateTime => typeof(DateTime),
                TypeCode.Decimal => typeof(decimal),
                TypeCode.Double => typeof(double),
                TypeCode.Int16 => typeof(short),
                TypeCode.Int32 => typeof(int),
                TypeCode.Int64 => typeof(long),
                TypeCode.SByte => typeof(sbyte),
                TypeCode.Single => typeof(float),
                TypeCode.String => typeof(string),
                TypeCode.UInt16 => typeof(ushort),
                TypeCode.UInt32 => typeof(uint),
                TypeCode.UInt64 => typeof(ulong),
                _ => typeof(object),
            };
            return this.Convert(value, targetType);
        }

        public bool ToBoolean(object value) => (bool)this.Convert(value, typeof(bool))!;

        public byte ToByte(object value) => (byte)this.Convert(value, typeof(byte))!;

        public char ToChar(object value) => (char)this.Convert(value, typeof(char))!;

        public DateTime ToDateTime(object value) => (DateTime)this.Convert(value, typeof(DateTime))!;

        public decimal ToDecimal(object value) => (decimal)this.Convert(value, typeof(decimal))!;

        public double ToDouble(object value) => (double)this.Convert(value, typeof(double))!;

        public short ToInt16(object value) => (short)this.Convert(value, typeof(short))!;

        public int ToInt32(object value) => (int)this.Convert(value, typeof(int))!;

        public long ToInt64(object value) => (long)this.Convert(value, typeof(long))!;

        public sbyte ToSByte(object value) => (sbyte)this.Convert(value, typeof(sbyte))!;

        public float ToSingle(object value) => (float)this.Convert(value, typeof(float))!;

        public string? ToString(object value) => (string?)this.Convert(value, typeof(string));

        public ushort ToUInt16(object value) => (ushort)this.Convert(value, typeof(ushort))!;

        public uint ToUInt32(object value) => (uint)this.Convert(value, typeof(uint))!;

        public ulong ToUInt64(object value) => (ulong)this.Convert(value, typeof(ulong))!;

        private static object? DeserializeExceptionData(JsonNode? node)
        {
            return node switch
            {
                System.Text.Json.Nodes.JsonObject jsonObject => jsonObject.ToDictionary(property => property.Key, property => DeserializeExceptionData(property.Value), StringComparer.Ordinal),
                System.Text.Json.Nodes.JsonArray jsonArray => jsonArray.Select(DeserializeExceptionData).ToArray(),
                System.Text.Json.Nodes.JsonValue jsonValue => DeserializeExceptionData(jsonValue.GetValue<JsonElement>()),
                null => null,
                _ => throw new JsonException("Unexpected exception data value."),
            };
        }

        private static object? DeserializeExceptionData(JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number => element.TryGetInt32(out int intValue) ? intValue : element.TryGetInt64(out long longValue) ? longValue : element.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => throw new JsonException("Unexpected exception data value."),
            };
        }
    }
}
