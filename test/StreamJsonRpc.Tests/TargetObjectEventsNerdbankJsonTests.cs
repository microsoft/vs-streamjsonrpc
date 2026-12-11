// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using PolyType;

public partial class TargetObjectEventsNerdbankJsonTests(ITestOutputHelper logger) : TargetObjectEventsTests(logger)
{
    protected override void InitializeFormattersAndHandlers()
    {
        this.serverMessageHandler = new HeaderDelimitedMessageHandler(this.serverStream, this.serverStream, new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider });
        this.clientMessageHandler = new HeaderDelimitedMessageHandler(this.clientStream, this.clientStream, new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider });
    }

    protected override JsonRpc CreateJsonRpcWithTargetObject<T>(IJsonRpcMessageHandler messageHandler, T targetObject, JsonRpcTargetOptions? options)
    {
        JsonRpc rpc = new(messageHandler);
        rpc.AddLocalRpcTarget(RpcTargetMetadata.FromShape(Witness.GeneratedTypeShapeProvider.GetTypeShapeOrThrow<T>()), targetObject, options);
        return rpc;
    }

    [GenerateShapeFor<Server>(IncludeMethods = MethodShapeFlags.PublicInstance)]
    [GenerateShapeFor<Client>(IncludeMethods = MethodShapeFlags.PublicInstance)]
    private partial class Witness;
}
