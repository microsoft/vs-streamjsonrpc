// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using PolyType;

public partial class ObserverMarshalingNerdbankJsonTests(ITestOutputHelper logger) : ObserverMarshalingTests(logger)
{
    protected override IJsonRpcMessageFormatter CreateFormatter() => new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider };

    [GenerateShapeFor<bool>]
    private partial class Witness;
}
