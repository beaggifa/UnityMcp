using System;

namespace UnityMcp.Editor
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class McpToolAttribute : Attribute
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string[] Groups { get; set; }
        public int TimeoutSeconds { get; set; }
        public Type InputType { get; set; }
        public string RequiresPackage { get; set; }

        public McpToolAttribute(string name)
        {
            Name = name;
            Groups = new[] { "core" };
            TimeoutSeconds = 120;
        }
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public sealed class McpParamAttribute : Attribute
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public bool Required { get; set; }

        public McpParamAttribute()
        {
        }

        public McpParamAttribute(string name)
        {
            Name = name;
        }
    }
}
