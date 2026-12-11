// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using PolyType;

public partial class MarshalableProxyNerdbankJsonTests(ITestOutputHelper logger) : MarshalableProxyTests(logger)
{
    protected override Type FormatterExceptionType => typeof(JsonException);

    protected override IJsonRpcMessageFormatter CreateFormatter() => new NerdbankJsonFormatter { TypeShapeProvider = Witness.GeneratedTypeShapeProvider };

    [GenerateShapeFor<bool>]
    private partial class Witness;
}
