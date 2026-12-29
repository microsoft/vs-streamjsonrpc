// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Diagnostics;

/// <summary>
/// <see cref="JsonRpc"/> tests that don't exercise the <see cref="IJsonRpcMessageHandler"/> or <see cref="IJsonRpcMessageFormatter"/>.
/// </summary>
public class JsonRpcSimpleTests(ITestOutputHelper logger) : TestBase(logger)
{
    [Fact]
    public void DisplayName_Default()
    {
        JsonRpc jsonRpc = new JsonRpc(new HeaderDelimitedMessageHandler(Stream.Null, CreateAnyFormatter()));
        Assert.Null(jsonRpc.DisplayName);
    }

    [Fact]
    public void DisplayName_Settable()
    {
        JsonRpc jsonRpc = new(new HeaderDelimitedMessageHandler(Stream.Null, CreateAnyFormatter()))
        {
            DisplayName = "Test name",
        };

        Assert.Equal("Test name", jsonRpc.DisplayName);
    }

    [Fact]
    public void TraceSource_DefaultHasNoListeners()
    {
        using var jsonRpc = new JsonRpc(CreateAnyHandler(Stream.Null));
        Assert.Empty(jsonRpc.TraceSource.Listeners);
        Assert.Equal(SourceLevels.ActivityTracing | SourceLevels.Warning, jsonRpc.TraceSource.Switch.Level);

        using var listener = new CollectingTraceListener();
        jsonRpc.TraceSource.Listeners.Add(listener);
        jsonRpc.TraceSource.TraceEvent(TraceEventType.Warning, (int)JsonRpc.TraceEvents.ExceptionNotSerializable, "Test warning");
        Assert.Equal(JsonRpc.TraceEvents.ExceptionNotSerializable, Assert.Single(listener.Ids));
    }

    [Fact]
    public void TraceSource_SetPreservesDefaultListener()
    {
        using var jsonRpc = new JsonRpc(CreateAnyHandler(Stream.Null));
        var source = new TraceSource("Custom", SourceLevels.Verbose);
        TraceListener listener = Assert.IsType<DefaultTraceListener>(source.Listeners["Default"]);

        jsonRpc.TraceSource = source;

        Assert.Same(source, jsonRpc.TraceSource);
        Assert.Same(listener, jsonRpc.TraceSource.Listeners["Default"]);
    }
}
