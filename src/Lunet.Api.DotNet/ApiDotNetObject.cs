// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using Lunet.Core;
using Scriban.Runtime;

namespace Lunet.Api.DotNet;

public class ApiDotNetObject : ScriptObject
{
    public ApiDotNetObject()
    {
        Assemblies = new ScriptArray<ScriptObject>();
        Namespaces = new ScriptArray<ScriptObject>();
        Objects = new ScriptObject();
        References = new ScriptObject();
    }

    public new void Clear()
    {
        Assemblies.Clear();
        Namespaces.Clear();
        Objects.Clear();
        References.Clear();
    }

    /// <summary>
    /// Gets the ordered collection of assemblies in the API reference.
    /// </summary>
    public ScriptArray<ScriptObject> Assemblies
    {
        get => this.GetSafeValue<ScriptArray<ScriptObject>>("assemblies") ?? throw new InvalidOperationException("The API assemblies collection is not initialized.");
        private init => this.SetValue("assemblies", value, true);
    }

    public ScriptArray<ScriptObject> Namespaces
    {
        get => this.GetSafeValue<ScriptArray<ScriptObject>>("namespaces") ?? throw new InvalidOperationException("The API namespaces collection is not initialized.");
        private init => this.SetValue("namespaces", value, true);
    }

    public ScriptObject Objects
    {
        get => this.GetSafeValue<ScriptObject>("objects") ?? throw new InvalidOperationException("The API objects collection is not initialized.");
        private init => this.SetValue("objects", value, true);
    }

    public ScriptObject References
    {
        get => this.GetSafeValue<ScriptObject>("references") ?? throw new InvalidOperationException("The API references collection is not initialized.");
        private init => this.SetValue("references", value, true);
    }
}
