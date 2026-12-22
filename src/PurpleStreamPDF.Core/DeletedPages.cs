using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Clears out what still points at pages that are no longer in the document, so a saved file holds only the sheets it shows.
/// A deleted page is only written if something still refers to it: a bookmark, a named destination, a link, a form field, the
/// page the file opens at, and so on. Anything that refers to it keeps it and all its content (drawings, images, fonts) in the file,
/// hidden but at full size. Run before every save, this also slims files saved before deleted pages were cleared out.
/// </summary>
public static class DeletedPages
{
    public static void Forget(PdfDocument document)
    {
        var cleanup = new Cleanup(document);
        if (cleanup.DeadPages.Count == 0) return;
        cleanup.Run();
    }

    sealed class Cleanup
    {
        readonly PdfDocument _document;
        readonly PdfDictionary _catalog;
        readonly HashSet<PdfDictionary> _livePages = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<PdfDictionary> _annotationsOfDeadPages = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<string> _deadNames = [];

        /// <summary>Page dictionaries still reachable from the document that are not in its page tree.</summary>
        public HashSet<PdfDictionary> DeadPages { get; } = new(ReferenceEqualityComparer.Instance);

        public Cleanup(PdfDocument document)
        {
            _document = document;
            _catalog = document.Internals.Catalog;
            foreach (PdfPage page in document.Pages) _livePages.Add(page);
            var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            FindDeadPages(seen);
            foreach (var page in DeadPages)
                if (page.Elements.GetObject("/Annots") is PdfArray annotations)
                    foreach (var item in annotations.Elements)
                        if (Resolve(item) is PdfDictionary annotation) _annotationsOfDeadPages.Add(annotation);
        }

        public void Run()
        {
            ForgetNamedDestinations();
            ForgetBookmarks();
            if (IsDeadTarget(_catalog.Elements["/OpenAction"])) _catalog.Elements.Remove("/OpenAction");
            ForgetLinksAndWidgetsOnLivePages();
            ForgetFormFields();
            // Whatever else still points at a deleted page (tags for accessibility, article threads, anything unusual)
            // loses that reference, so nothing can keep a deleted page in the file.
            var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            DropReferencesToDeadPages(seen);
        }

        IEnumerable<PdfObject> Roots()
        {
            yield return _catalog;
            yield return _document.Info;
        }

        static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

        bool IsDeadPage(PdfItem? item) => Resolve(item) is PdfDictionary dictionary && DeadPages.Contains(dictionary);

        static bool IsPage(PdfDictionary dictionary) => dictionary.Elements.GetName("/Type") == "/Page";

        // The walks keep their own stack of what is left to visit: each bookmark points at the next, so in a file with
        // thousands of them recursion would run out of stack, which ends the program.

        void FindDeadPages(HashSet<PdfObject> seen)
        {
            var toVisit = new Stack<PdfItem?>(Roots());
            while (toVisit.TryPop(out var item))
            {
                if (Resolve(item) is not PdfObject value || !seen.Add(value)) continue;
                if (value is PdfDictionary dictionary)
                {
                    if (IsPage(dictionary) && !_livePages.Contains(dictionary)) DeadPages.Add(dictionary); // what only a deleted page holds is going anyway
                    else foreach (var key in dictionary.Elements.Keys) toVisit.Push(dictionary.Elements[key]);
                }
                else if (value is PdfArray array)
                    foreach (var element in array.Elements) toVisit.Push(element);
            }
        }

        /// <summary>True for a destination or action that goes to a deleted page, directly or by a name that went with it.</summary>
        bool IsDeadTarget(PdfItem? target)
        {
            switch (Resolve(target))
            {
                case PdfArray destination:
                    return destination.Elements.Count > 0 && IsDeadPage(destination.Elements[0]);
                case PdfName name:
                    return _deadNames.Contains(name.Value.TrimStart('/'));
                case PdfString name:
                    return _deadNames.Contains(name.Value);
                case PdfDictionary dictionary when dictionary.Elements.ContainsKey("/D"): // a destination held in a dictionary, or a go-to action
                    return dictionary.Elements.GetName("/S") is "" or "/GoTo" && IsDeadTarget(dictionary.Elements["/D"]);
                default:
                    return false;
            }
        }

        void ForgetNamedDestinations()
        {
            // The old way: a dictionary of names in the catalog.
            if (_catalog.Elements.GetObject("/Dests") is PdfDictionary dests)
                foreach (var key in dests.Elements.Keys.ToList())
                    if (IsDeadTarget(dests.Elements[key]))
                    {
                        _deadNames.Add(key.TrimStart('/'));
                        dests.Elements.Remove(key);
                    }

            // The newer way: a name tree. The ones that stay are gathered into its top node, which a name tree allows.
            if (_catalog.Elements.GetObject("/Names") is not PdfDictionary names || names.Elements.GetObject("/Dests") is not PdfDictionary tree) return;
            var pairs = new List<(PdfItem Name, PdfItem Value)>();
            CollectNameTree(tree, pairs, new HashSet<PdfObject>(ReferenceEqualityComparer.Instance));
            var kept = new PdfArray(_document);
            foreach (var (name, value) in pairs)
            {
                if (IsDeadTarget(value))
                {
                    if (name is PdfString text) _deadNames.Add(text.Value);
                    continue;
                }
                kept.Elements.Add(name);
                kept.Elements.Add(value);
            }
            tree.Elements.Remove("/Kids");
            tree.Elements.Remove("/Limits");
            tree.Elements["/Names"] = kept;
        }

        static void CollectNameTree(PdfDictionary node, List<(PdfItem, PdfItem)> pairs, HashSet<PdfObject> seen)
        {
            if (!seen.Add(node)) return;
            if (node.Elements.GetObject("/Names") is PdfArray names)
                for (int i = 0; i + 1 < names.Elements.Count; i += 2) pairs.Add((names.Elements[i], names.Elements[i + 1]));
            if (node.Elements.GetObject("/Kids") is PdfArray kids)
                foreach (var kid in kids.Elements)
                    if (Resolve(kid) is PdfDictionary child) CollectNameTree(child, pairs, seen);
        }

        /// <summary>
        /// Drops the bookmarks that go to deleted pages. One that has bookmarks under it that stay is kept as a heading without a target;
        /// a heading with no target of its own goes when every bookmark under it went.
        /// </summary>
        void ForgetBookmarks()
        {
            if (_catalog.Elements.GetObject("/Outlines") is not PdfDictionary root) return;
            int visible = Relink(root, new HashSet<PdfObject>(ReferenceEqualityComparer.Instance));
            if (!root.Elements.ContainsKey("/First")) _catalog.Elements.Remove("/Outlines");
            else root.Elements["/Count"] = new PdfInteger(visible);
        }

        /// <summary>Keeps the children of <paramref name="parent"/> that stay, linked up again; returns how many show when it is open.</summary>
        int Relink(PdfDictionary parent, HashSet<PdfObject> seen)
        {
            var kept = new List<(PdfDictionary Item, PdfItem Reference)>();
            int visible = 0;
            var next = parent.Elements["/First"];
            while (Resolve(next) is PdfDictionary item && seen.Add(item))
            {
                var reference = next!;
                next = item.Elements["/Next"];
                bool hadChildren = item.Elements.ContainsKey("/First");
                int itemVisible = Relink(item, seen);
                bool hasChildren = item.Elements.ContainsKey("/First");
                bool deadTarget = IsDeadTarget(item.Elements["/Dest"]) || IsDeadTarget(item.Elements["/A"]);
                if (deadTarget)
                {
                    item.Elements.Remove("/Dest");
                    item.Elements.Remove("/A");
                }
                if ((deadTarget || hadChildren) && !hasChildren && !HasOwnTarget(item)) continue;
                kept.Add((item, reference));
                bool open = item.Elements.GetInteger("/Count") > 0;
                visible += 1 + (open ? itemVisible : 0);
            }

            parent.Elements.Remove("/First");
            parent.Elements.Remove("/Last");
            if (kept.Count == 0)
            {
                if (parent.Elements.ContainsKey("/Count") && parent.Elements.ContainsKey("/Title")) parent.Elements.Remove("/Count");
                return 0;
            }
            parent.Elements["/First"] = kept[0].Reference;
            parent.Elements["/Last"] = kept[^1].Reference;
            for (int i = 0; i < kept.Count; i++)
            {
                var item = kept[i].Item;
                if (i > 0) item.Elements["/Prev"] = kept[i - 1].Reference; else item.Elements.Remove("/Prev");
                if (i < kept.Count - 1) item.Elements["/Next"] = kept[i + 1].Reference; else item.Elements.Remove("/Next");
            }
            if (parent.Elements.ContainsKey("/Title")) // a bookmark, not the root: its count is negative when it is closed
                parent.Elements["/Count"] = new PdfInteger(parent.Elements.GetInteger("/Count") < 0 ? -visible : visible);
            return visible;
        }

        static bool HasOwnTarget(PdfDictionary item) => item.Elements.ContainsKey("/Dest") || item.Elements.ContainsKey("/A");

        /// <summary>On the pages that stay: links to deleted pages go, and markups that still name a deleted page as theirs name this one.</summary>
        void ForgetLinksAndWidgetsOnLivePages()
        {
            foreach (PdfPage page in _document.Pages)
            {
                if (page.Elements.GetObject("/Annots") is not PdfArray annotations) continue;
                for (int i = annotations.Elements.Count - 1; i >= 0; i--)
                {
                    if (Resolve(annotations.Elements[i]) is not PdfDictionary annotation) continue;
                    if (annotation.Elements.GetName("/Subtype") == "/Link"
                        && (IsDeadTarget(annotation.Elements["/Dest"]) || IsDeadTarget(annotation.Elements["/A"])))
                    {
                        annotations.Elements.RemoveAt(i);
                        continue;
                    }
                    if (IsDeadPage(annotation.Elements["/P"]) && page.Reference is { } reference) annotation.Elements["/P"] = reference;
                }
            }
        }

        /// <summary>Form fields lose the boxes that were on deleted pages; a field left with none goes.</summary>
        void ForgetFormFields()
        {
            if (_catalog.Elements.GetObject("/AcroForm") is not PdfDictionary form || form.Elements.GetObject("/Fields") is not PdfArray fields) return;
            PruneFields(fields, new HashSet<PdfObject>(ReferenceEqualityComparer.Instance));
        }

        void PruneFields(PdfArray fields, HashSet<PdfObject> seen)
        {
            for (int i = fields.Elements.Count - 1; i >= 0; i--)
            {
                if (Resolve(fields.Elements[i]) is not PdfDictionary field || !seen.Add(field)) continue;
                if (field.Elements.GetObject("/Kids") is PdfArray kids && kids.Elements.Count > 0)
                {
                    PruneFields(kids, seen);
                    if (kids.Elements.Count == 0) fields.Elements.RemoveAt(i);
                }
                else if (field.Elements.GetName("/Subtype") == "/Widget"
                    && (IsDeadPage(field.Elements["/P"]) || _annotationsOfDeadPages.Contains(field)))
                    fields.Elements.RemoveAt(i);
            }
        }

        void DropReferencesToDeadPages(HashSet<PdfObject> seen)
        {
            var toVisit = new Stack<PdfItem?>(Roots());
            while (toVisit.TryPop(out var item))
            {
                if (Resolve(item) is not PdfObject value || !seen.Add(value)) continue;
                if (value is PdfDictionary dictionary)
                {
                    if (DeadPages.Contains(dictionary)) continue;
                    foreach (var key in dictionary.Elements.Keys.ToList())
                    {
                        if (IsDeadPage(dictionary.Elements[key])) dictionary.Elements.Remove(key);
                        else toVisit.Push(dictionary.Elements[key]);
                    }
                }
                else if (value is PdfArray array)
                {
                    for (int i = 0; i < array.Elements.Count; i++)
                    {
                        if (IsDeadPage(array.Elements[i])) array.Elements[i] = PdfNull.Value;
                        else toVisit.Push(array.Elements[i]);
                    }
                }
            }
        }
    }
}
