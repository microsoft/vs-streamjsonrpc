// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using PolyType;

public partial class WebSocketMessageHandlerNerdbankJsonTests(ITestOutputHelper logger)
    : WebSocketMessageHandlerTests(new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider }, logger)
{
    [GenerateShapeFor<bool>]
    private partial class Witness;
}
