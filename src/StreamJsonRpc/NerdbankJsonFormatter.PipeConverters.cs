// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.IO.Pipelines;
using Nerdbank.Json;
using Nerdbank.Streams;

namespace StreamJsonRpc;

/// <summary>
/// Contains converters for stream and pipe RPC tokens.
/// </summary>
public partial class NerdbankJsonFormatter
{
    private static class PipeConverters
    {
        private static ulong ReadToken(ref JsonReader reader)
            => ulong.Parse(reader.ReadNumberToken(), NumberStyles.None, CultureInfo.InvariantCulture);

        private static void WriteToken(ref JsonWriter writer, ulong? token)
        {
            if (token is ulong value)
            {
                writer.WriteNumberValue(value);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        internal sealed class DuplexPipeConverter : JsonConverter<IDuplexPipe>
        {
            private readonly NerdbankJsonFormatter formatter;

            internal DuplexPipeConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

            public override IDuplexPipe? Read(ref JsonReader reader, SerializationContext context)
            {
                if (reader.TryReadNull())
                {
                    return null;
                }

                return this.formatter.DuplexPipeTracker.GetPipe(ReadToken(ref reader));
            }

            public override void Write(ref JsonWriter writer, IDuplexPipe? value, SerializationContext context)
            {
                if (value is null)
                {
                    writer.WriteNullValue();
                    return;
                }

                ulong? token = this.formatter.DuplexPipeTracker.GetULongToken(value);
                if (token is ulong valueToken)
                {
                    writer.WriteNumberValue(valueToken);
                }
                else
                {
                    writer.WriteNullValue();
                }
            }
        }

        internal sealed class PipeReaderConverter : JsonConverter<PipeReader>
        {
            private readonly NerdbankJsonFormatter formatter;

            internal PipeReaderConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

            public override PipeReader? Read(ref JsonReader reader, SerializationContext context)
            {
                if (reader.TryReadNull())
                {
                    return null;
                }

                return this.formatter.DuplexPipeTracker.GetPipeReader(ReadToken(ref reader));
            }

            public override void Write(ref JsonWriter writer, PipeReader? value, SerializationContext context)
            {
                ulong? token = this.formatter.DuplexPipeTracker.GetULongToken(value);
                WriteToken(ref writer, token);
            }
        }

        internal sealed class PipeWriterConverter : JsonConverter<PipeWriter>
        {
            private readonly NerdbankJsonFormatter formatter;

            internal PipeWriterConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

            public override PipeWriter? Read(ref JsonReader reader, SerializationContext context)
            {
                if (reader.TryReadNull())
                {
                    return null;
                }

                return this.formatter.DuplexPipeTracker.GetPipeWriter(ReadToken(ref reader));
            }

            public override void Write(ref JsonWriter writer, PipeWriter? value, SerializationContext context)
            {
                ulong? token = this.formatter.DuplexPipeTracker.GetULongToken(value);
                WriteToken(ref writer, token);
            }
        }

        internal sealed class StreamConverter : JsonConverter<Stream>
        {
            private readonly NerdbankJsonFormatter formatter;

            internal StreamConverter(NerdbankJsonFormatter formatter) => this.formatter = formatter;

            public override Stream? Read(ref JsonReader reader, SerializationContext context)
            {
                if (reader.TryReadNull())
                {
                    return null;
                }

                return this.formatter.DuplexPipeTracker.GetPipe(ReadToken(ref reader)).AsStream();
            }

            public override void Write(ref JsonWriter writer, Stream? value, SerializationContext context)
            {
                ulong? token = this.formatter.DuplexPipeTracker.GetULongToken(value?.UsePipe());
                WriteToken(ref writer, token);
            }
        }
    }
}
