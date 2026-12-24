using System;
using System.Text.RegularExpressions;

namespace SemanticOverlay.NativeHost
{
    // Small audited alias set, not fuzzy similarity or a general semantic model.
    // Only an explicit definition at the beginning may establish identity.
    internal static class TermSenseIdentity
    {
        private static readonly string[][] senses = {
            new[] { "api-interface", "API", "应用程序接口|应用编程接口|application\\s+programming\\s+interface" },
            new[] { "rag-retrieval", "RAG", "检索增强(?:式)?生成|retrieval[ -]+augmented\\s+generation" },
            new[] { "llm-language", "LLM", "(?:大|大型|大规模)语言模型|large\\s+language\\s+model" },
            new[] { "pmf-product", "PMF", "产品市场匹配|产品与市场的匹配|product[ -]+market\\s+fit" },
            new[] { "moe-experts", "MoE", "混合专家(?:模型)?|mixture\\s+of\\s+experts" }
        };
        internal static string Canonical(string definition)
        {
            if (String.IsNullOrWhiteSpace(definition) || definition.Length > 8000) return null;
            string head = definition.Trim();
            if (head.Length > 240) head = head.Substring(0, 240);
            if (Regex.IsMatch(head, "不是|并非|不指|不代表|可能|或许|不确定|无法确定|也可指|也指|另一种|not\\b|might\\b|may\\b", RegexOptions.IgnoreCase)) return null;
            foreach (var sense in senses)
            {
                string prefix = @"^(?:(?:这里|本段|本句)(?:的)?\s*)?(?:" + sense[1] + @"\s*)?" +
                    @"(?:(?:通常|一般)?(?:就是|是指|是|指|表示|意为|的意思是|means|stands for|is)\s*)?[（(\s]*";
                if (Regex.IsMatch(head, prefix + "(?:" + sense[2] + @")(?=$|[\s，,。.;；:：)）])", RegexOptions.IgnoreCase))
                    return "known-definition-v1:" + sense[0];
            }
            return null;
        }
    }
}
