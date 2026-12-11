// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using PolyType;

public partial class AsyncEnumerableNerdbankJsonTests(ITestOutputHelper logger) : AsyncEnumerableTests(logger)
{
    protected override void InitializeFormattersAndHandlers()
    {
        this.serverMessageFormatter = new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider };
        this.clientMessageFormatter = new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider };
    }

    [GenerateShapeFor<bool>]
    private partial class Witness;
}
