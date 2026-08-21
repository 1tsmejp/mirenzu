using System;
using System.Collections.Generic;
using VideoOS.Platform;

namespace Mirenzu.Services
{
    /// <summary>
    /// Helpers for walking Milestone's item hierarchy. GetItemsByKind returns
    /// folder ROOTS (per-site placeholder folder -> camera groups -> cameras),
    /// so real cameras only appear by recursing GetChildren().
    /// </summary>
    public static class ItemTree
    {
        public static bool IsLeaf(Item item, Guid kind) =>
            item.FQID.Kind == kind && item.FQID.FolderType == FolderType.No;

        /// <summary>Kind-placeholder folder (e.g. the per-site "Cameras" root named after the site).</summary>
        public static bool IsKindPlaceholder(Item item) => item.FQID.ObjectId == item.FQID.Kind;

        /// <summary>All leaf items of the given kind under the given roots (deduped by ObjectId).</summary>
        public static List<Item> FlattenLeaves(IEnumerable<Item> roots, Guid kind)
        {
            var result = new List<Item>();
            var seen = new HashSet<Guid>();
            foreach (var root in roots)
                Walk(root, kind, result, seen, depth: 0);
            return result;
        }

        private static void Walk(Item item, Guid kind, List<Item> result, HashSet<Guid> seen, int depth)
        {
            if (depth > 6)
                return; // hierarchy safety valve
            if (IsLeaf(item, kind))
            {
                if (seen.Add(item.FQID.ObjectId))
                    result.Add(item);
                return;
            }
            List<Item> children;
            try { children = item.GetChildren(); }
            catch { return; }
            if (children == null)
                return;
            foreach (var child in children)
                Walk(child, kind, result, seen, depth + 1);
        }
    }
}
