// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace StreamJsonRpc.Tests;

public class JsonRpcTestCompatibility : global::StreamJsonRpc.JsonRpc
{
    public JsonRpcTestCompatibility(IJsonRpcMessageHandler messageHandler)
        : base(messageHandler)
    {
    }

    public JsonRpcTestCompatibility(IJsonRpcMessageHandler messageHandler, object? target)
        : base(messageHandler, target)
    {
    }

    public JsonRpcTestCompatibility(Stream stream)
        : base(CreateHandler(stream))
    {
    }

    public JsonRpcTestCompatibility(Stream stream, object? target)
        : base(CreateHandler(stream), target)
    {
    }

    public JsonRpcTestCompatibility(Stream? sendingStream, Stream? receivingStream)
        : base(CreateHandler(sendingStream, receivingStream))
    {
    }

    public JsonRpcTestCompatibility(Stream? sendingStream, Stream? receivingStream, object? target)
        : base(CreateHandler(sendingStream, receivingStream), target)
    {
    }

    public static JsonRpcTestCompatibility Attach(Stream stream, object? target = null)
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        return Attach(stream, stream, target);
    }

    public static JsonRpcTestCompatibility Attach(Stream? sendingStream, Stream? receivingStream, object? target = null)
    {
        if (sendingStream is null && receivingStream is null)
        {
            throw new ArgumentException("At least one stream must be specified.");
        }

        var rpc = new JsonRpcTestCompatibility(CreateHandler(sendingStream, receivingStream), target);
        try
        {
            if (receivingStream is not null)
            {
                rpc.StartListening();
            }

            return rpc;
        }
        catch
        {
            rpc.Dispose();
            throw;
        }
    }

    public static T Attach<T>(Stream stream)
        where T : class
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        return Attach<T>(stream, stream);
    }

    public static T Attach<T>(Stream? sendingStream, Stream? receivingStream)
        where T : class
    {
        var rpc = new JsonRpcTestCompatibility(CreateHandler(sendingStream, receivingStream));
        try
        {
            T proxy = rpc.Attach<T>();
            rpc.StartListening();
            return proxy;
        }
        catch
        {
            rpc.Dispose();
            throw;
        }
    }

    private static IJsonRpcMessageHandler CreateHandler(Stream stream)
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        return new global::StreamJsonRpc.HeaderDelimitedMessageHandler(stream, new JsonMessageFormatter());
    }

    private static IJsonRpcMessageHandler CreateHandler(Stream? sendingStream, Stream? receivingStream)
        => new global::StreamJsonRpc.HeaderDelimitedMessageHandler(sendingStream, receivingStream, new JsonMessageFormatter());
}
