// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using PolyType;

public partial class DuplexPipeMarshalingNerdbankJsonTests(ITestOutputHelper logger) : DuplexPipeMarshalingTests(logger)
{
    protected override void InitializeFormattersAndHandlers()
    {
        this.serverMessageFormatter = new NerdbankJsonFormatter { MultiplexingStream = this.serverMx, TypeShapeProvider = Witness.GeneratedTypeShapeProvider };
        this.clientMessageFormatter = new NerdbankJsonFormatter { MultiplexingStream = this.clientMx, TypeShapeProvider = Witness.GeneratedTypeShapeProvider };
    }

    [GenerateShapeFor<bool>]
    private partial class Witness;
}
