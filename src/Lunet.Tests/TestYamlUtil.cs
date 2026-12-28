// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq;
using Lunet.Yaml;
using NUnit.Framework;
using Scriban.Parsing;
using Scriban.Runtime;

namespace Lunet.Tests;

public class TestYamlUtil
{
    [TestCase("\r\n", 87)]
    [TestCase("\n", 79)]
    public void TestYamlFrontMatter(string newLine, int expectedOffset)
    {
        TextPosition position;
        var input = string.Join(newLine, new[]
        {
            "---",
            "name: yes",
            "intvalue: 12351235",
            "floatvalue: 12.3",
            "boooo: ",
            "  - a",
            "  - b",
            "  - c",
            "---",
            "Yo",
            string.Empty,
        });
        var result = YamlUtil.FromYamlFrontMatter(input, out position);

        Assert.AreEqual(new TextPosition(expectedOffset, 8, 3), position);

        Assert.IsInstanceOf<ScriptObject>(result);
        var scriptObject = result as ScriptObject ?? throw new InvalidOperationException("Expected a ScriptObject");
        Assert.AreEqual(4, scriptObject.Keys.Count);
        var keys = scriptObject.Keys.ToList();
        keys.Sort();
        Assert.AreEqual(new List<string>()
        {
            "boooo",
            "floatvalue",
            "intvalue",
            "name"                
        }, keys);

        Assert.AreEqual(true, scriptObject["name"]);
        Assert.AreEqual(12351235, scriptObject["intvalue"]);
        Assert.AreEqual(12.3, scriptObject["floatvalue"]);
        Assert.AreEqual(new ScriptArray()
        {
            "a",
            "b",
            "c"
        }, scriptObject["boooo"]);

        var remaining = input.Substring(position.Offset).Trim();
        Assert.AreEqual("Yo", remaining);
    }
}
