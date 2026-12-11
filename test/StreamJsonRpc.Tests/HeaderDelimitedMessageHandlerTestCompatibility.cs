// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.IO.Pipelines;

namespace StreamJsonRpc.Tests;

public class HeaderDelimitedMessageHandlerTestCompatibility : global::StreamJsonRpc.HeaderDelimitedMessageHandler
{
    public HeaderDelimitedMessageHandlerTestCompatibility(Stream stream)
        : base(stream, new JsonMessageFormatter())
    {
    }

    public HeaderDelimitedMessageHandlerTestCompatibility(Stream? sendingStream, Stream? receivingStream)
        : base(sendingStream, receivingStream, new JsonMessageFormatter())
    {
    }

    public HeaderDelimitedMessageHandlerTestCompatibility(Stream duplexStream, IJsonRpcMessageFormatter formatter)
        : base(duplexStream, formatter)
    {
    }

    public HeaderDelimitedMessageHandlerTestCompatibility(Stream? sendingStream, Stream? receivingStream, IJsonRpcMessageFormatter formatter)
        : base(sendingStream, receivingStream, formatter)
    {
    }

    public HeaderDelimitedMessageHandlerTestCompatibility(IDuplexPipe pipe, IJsonRpcMessageFormatter formatter)
        : base(pipe, formatter)
    {
    }

    public HeaderDelimitedMessageHandlerTestCompatibility(PipeWriter? writer, PipeReader? reader, IJsonRpcMessageFormatter formatter)
        : base(writer, reader, formatter)
    {
    }
}
