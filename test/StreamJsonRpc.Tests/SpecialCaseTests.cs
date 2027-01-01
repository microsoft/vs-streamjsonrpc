// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Diagnostics;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Streams;

public class SpecialCaseTests : TestBase
{
    public SpecialCaseTests(ITestOutputHelper logger)
        : base(logger)
    {
    }

    [Fact]
    public async Task ExceptionDetailsSurviveMultipleRpcHops_CommonErrorData()
    {
        await this.ExceptionDetailsSurviveMultipleRpcHopsAsync(ExceptionProcessing.CommonErrorData);
    }

    [Fact]
    public async Task ExceptionDetailsSurviveMultipleRpcHops_ISerializable()
    {
        RemoteInvocationException exception = await this.ExceptionDetailsSurviveMultipleRpcHopsAsync(ExceptionProcessing.ISerializable);
        RemoteInvocationException forwardingException = Assert.IsType<RemoteInvocationException>(exception.InnerException);
        InvalidOperationException originalException = Assert.IsType<InvalidOperationException>(forwardingException.InnerException);
        Assert.Equal(ThrowingServer.ExceptionMessage, originalException.Message);
    }

    /// <summary>
    /// Verifies that if the server fails to transmit a response, it drops the connection to avoid a client hang
    /// while waiting for the response.
    /// </summary>
    [Fact]
    public async Task ResponseTransmissionFailureDropsConnection()
    {
        var pair = FullDuplexStream.CreatePair();
        var clientRpc = JsonRpc.Attach(new HeaderDelimitedMessageHandler(pair.Item1, CreateAnyFormatter()));
        var serverRpc = new JsonRpc(new ThrowingMessageHandler(pair.Item2), new Server());
        serverRpc.StartListening();
        await Assert.ThrowsAsync<ConnectionLostException>(() => clientRpc.InvokeAsync("Hi"));
    }

    [Fact]
    public async Task TraceListenerThrows_CausesDisconnect()
    {
        var pair = FullDuplexStream.CreatePair();
        var serverRpc = new JsonRpc(new HeaderDelimitedMessageHandler(pair.Item1, CreateAnyFormatter()))
        {
            TraceSource =
            {
                Switch = { Level = SourceLevels.All },
                Listeners = { new ThrowingTraceListener() },
            },
        };
        serverRpc.StartListening();
        int bytesRead = await pair.Item2.ReadAsync(new byte[1], 0, 1, this.TimeoutToken);
        Assert.Equal(0, bytesRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendFailureObservesAbandonedResponse(bool sendFailsFirst)
    {
        // UnobservedTaskException is process-wide. Tag this response fault so failures from
        // other requests or concurrently executing tests cannot affect the result.
        string marker = Guid.NewGuid().ToString();
        bool unobserved = false;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            WeakReference responseFault = await ExerciseRaceAsync();
            await this.AssertWeakReferenceGetsCollectedAsync(responseFault);
            GC.WaitForPendingFinalizers();
            Assert.False(Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            if (args.Exception.InnerException is ConnectionLostException ex && ex.Message == marker)
            {
                Volatile.Write(ref unobserved, true);
                args.SetObserved();
            }
        }

        async Task<WeakReference> ExerciseRaceAsync()
        {
            (Stream local, Stream peer) = FullDuplexStream.CreatePair();
            using var rpc = new GatedSendRpc(CreateAnyHandler(local));
            using var resume = new ManualResetEventSlim(!sendFailsFirst);
            var abandoned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var responseFailure = new ConnectionLostException(marker);
            rpc.TraceSource.Switch.Level = SourceLevels.Warning;
            rpc.TraceSource.Listeners.Add(new AbandonmentListener(() =>
            {
                abandoned.TrySetResult(true);
                resume.Wait(this.TimeoutToken);
                throw responseFailure;
            }));

            rpc.StartListening();
            Task request = rpc.InvokeAsync("request");
            peer.Dispose();
            try
            {
                await abandoned.Task.WithCancellation(this.TimeoutToken);
                if (!sendFailsFirst)
                {
                    await rpc.Completion.WithCancellation(this.TimeoutToken);
                }

                var writeFailure = new IOException("Send failed");
                rpc.PendingSend.SetException(writeFailure);
                Assert.Same(writeFailure, await Assert.ThrowsAsync<IOException>(() => request).WithCancellation(this.TimeoutToken));
            }
            finally
            {
                resume.Set();
            }

            await rpc.Completion.WithCancellation(this.TimeoutToken);
            return new WeakReference(responseFailure);
        }
    }

    private async Task<RemoteInvocationException> ExceptionDetailsSurviveMultipleRpcHopsAsync(ExceptionProcessing exceptionStrategy)
    {
        (Stream firstClientStream, Stream firstServerStream) = FullDuplexStream.CreatePair();
        (Stream secondClientStream, Stream secondServerStream) = FullDuplexStream.CreatePair();
        using JsonRpc secondClient = CreateJsonRpc(secondClientStream, exceptionStrategy);
        using JsonRpc secondServer = CreateJsonRpc(secondServerStream, exceptionStrategy, new ThrowingServer());
        using JsonRpc firstServer = CreateJsonRpc(firstServerStream, exceptionStrategy, new ForwardingServer(secondClient));
        using JsonRpc firstClient = CreateJsonRpc(firstClientStream, exceptionStrategy);

        RemoteInvocationException exception = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => firstClient.InvokeAsync(nameof(ForwardingServer.ForwardAsync)));

        CommonErrorData forwardingError = Assert.IsType<CommonErrorData>(exception.DeserializedErrorData);
        Assert.Equal(typeof(RemoteInvocationException).FullName, forwardingError.TypeName);
        Assert.Contains(nameof(ForwardingServer.ForwardAsync), forwardingError.StackTrace);

        CommonErrorData originalError = Assert.IsType<CommonErrorData>(forwardingError.Inner);
        Assert.Equal(typeof(InvalidOperationException).FullName, originalError.TypeName);
        Assert.Equal(ThrowingServer.ExceptionMessage, originalError.Message);
        Assert.Contains(nameof(ThrowingServer.Throw), originalError.StackTrace);
        return exception;

        static JsonRpc CreateJsonRpc(Stream stream, ExceptionProcessing exceptionStrategy, object? target = null)
        {
            var rpc = new JsonRpc(new HeaderDelimitedMessageHandler(stream, CreateAnyFormatter()))
            {
                ExceptionStrategy = exceptionStrategy,
            };
            if (target is not null)
            {
                rpc.AddLocalRpcTarget(target);
            }

            rpc.StartListening();
            return rpc;
        }
    }

    private class Server
    {
        public void Hi()
        {
        }
    }

    private class ForwardingServer
    {
        private readonly JsonRpc nextClient;

        internal ForwardingServer(JsonRpc nextClient)
        {
            this.nextClient = nextClient;
        }

        public async Task ForwardAsync() => await this.nextClient.InvokeAsync(nameof(ThrowingServer.Throw));
    }

    private class ThrowingServer
    {
        internal const string ExceptionMessage = "Exception from the second server.";

        public void Throw() => throw new InvalidOperationException(ExceptionMessage);
    }

    private class ThrowingMessageHandler : HeaderDelimitedMessageHandler
    {
        public ThrowingMessageHandler(Stream duplexStream)
            : base(duplexStream, new SystemTextJsonFormatter())
        {
        }

        protected override void Write(JsonRpcMessage content, CancellationToken cancellationToken)
        {
            throw new FileNotFoundException();
        }
    }

    private sealed class GatedSendRpc(IJsonRpcMessageHandler handler) : JsonRpc(handler)
    {
        internal TaskCompletionSource<bool> PendingSend { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => new(this.PendingSend.Task);
    }

    private sealed class AbandonmentListener(Action onAbandoned) : DefaultTraceListener
    {
        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
        {
            if (id == (int)JsonRpc.TraceEvents.RequestAbandonedByRemote)
            {
                onAbandoned();
            }
        }
    }

    private class ThrowingTraceListener : TraceListener
    {
        public override void Write(string? message)
        {
            throw new NotImplementedException();
        }

        public override void WriteLine(string? message)
        {
            throw new NotImplementedException();
        }
    }
}
