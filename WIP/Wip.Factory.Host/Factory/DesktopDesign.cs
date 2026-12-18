using System.Text.Json;
using Wip.Factory.Agents.Core.Tools;
using Wip.Factory.Core.Io;
using Wip.Factory.Wip.Isolation;

namespace Wip.Factory.Host.Factory;

// Host-owned binding, independent of the writable candidate and tied to the four votes.
internal sealed record DesktopDesign(string Item, string Contract, string Head, string Worktree,
    string Receipt, string Digest, string Design, string SourceHash)
{
    internal const string Module = "src/daymark.rs";
    private const string Regions =
        """
        "list":[["Navigation",0,0,196,640],["Header",228,24,660,68],["Project filter",228,103,660,42],["Task card",228,166,660,390],["Actions",228,582,660,40]],
        "editor":[["Brand rail",0,0,196,640],["Heading",228,30,660,72],["Form",228,126,660,462]]
        """;

    internal const string Brief =
        """
        Daymark native design system v1. Use this reviewed component library. Copy the two region arrays verbatim:
        """ + "\n" + Regions + "\n" +
        """
        Exact typePx {meta:13,body:16,title:32}, spacePx {small:8,medium:16,large:24}.
        Colors surface #FFFFFF, text #19223C, onAccent #FFFFFF, error #AD223C.
        Choose accent from #4F46D8, #364FBB, #6741BF or #00675F. Set focus equal to accent.
        Fixed component anatomy: pale #F3F5FB canvas, dark text-color navigation rail, geometric brand mark,
        All tasks / Active / Completed with counts, filled selected tab, local storage indicator.
        Header with summary and primary New task. Labeled Project field and Apply. Rounded white task card.
        Empty view has a vector checklist and Ctrl+N instruction. Populated: five 66px rows per page,
        checkbox native 28x28 at x=248, gap to title x=286 w=166, project x=464 w=126,
        ISO date x=604 w=136, high/low priority chip x=760 w=96. Ellipsize overflow.
        Selected row pale blue. Edit and Delete disabled with muted text without selection. Single Delete removes immediately.
        Editor uses four labeled text inputs, two full-width then two side by side, inline Required error strip,
        Cancel and Save task, no new controls. Buttons have hover fill and keyboard focus outline.
        Fixed native component semantics are part of the handoff; refine them, do not contradict or add commands.
        All buttons 9px radius. Primary New task and Save task use accent with white text. Secondary Apply, Edit,
        Delete and Cancel use white with subtle outline and dark text. Enabled buttons have hover fill, disabled stay white
        with muted #53637C and skip focus. Focus is always visible. Use exactly this focus matrix without extras:
        white inset outline for primary buttons and every nav tab, accent inset outline for secondary buttons,
        rows and checkboxes, accent border for inputs. No opacity, timers, hover selection or additional keys.
        Invalid field feedback is the inline strip. Input outline remains focus color. No hidden controls in tab order.
        All list shortcuts operate on the selected visible row. Arrows and PgUp/PgDn change selection.
        Click a row to select. Click checkbox or use Space in list mode to toggle exactly once; Delete removes in one press.
        Ctrl+F or filter click enters text mode; Space/Delete edit the field only, Enter applies or resets and returns to list.
        Ctrl+1,2,3 switch views outside the editor. Ctrl+N opens a blank form, Ctrl+E fills selection.
        Tab title/project/date/priority. Ctrl+A selects field contents. Enter saves, restores list focus and selects saved row.
        Empty title shows Required. Invalid date or priority shows inline error. All rejections preserve fields, selection and store.
        Esc cancels even after invalid input, discards draft, closes editor, returns to list. Empty list has no selection.
        Type values vN are equivalence symbols, never literal strings. Date test values are valid ISO dates.
        Priority test values are valid high or low. Accept case-insensitively, normalize to lowercase.
        Restart loads tasks with All selected, no filter and first visible row selected. Never restore stale selection.
        Only tasks persist. Selection persists through a view switch only when still visible, otherwise select first visible.
        Visibility checks are not selection requirements. Never write vN placeholders into any design field.
        The native focus matrix, restart, validation and selection rules are binding. Refer to these by name,
        never invent alternative behaviors. Define the responsive states for the fixed viewport, palette and measurable checks.
        Never require a second activation, a dialog or any other layout. No alternatives or extra fields.
        """;

    internal const string Adapter =
        """
        The factory has already compiled the approved design into src/daymark.rs, a native FLTK view module.
        This is authoritative over generic UI construction suggestions. Use it UNCHANGED via mod daymark; in src/main.rs.
        No second UI, window, theme or keyboard handler. Use fltk = { version = "=1.5.24", features = ["fltk-bundled"] }.
        Implement the application, storage, tests and the adapter. Import daymark::{Board,Row,Action}.
        Initialize let app = fltk::app::App::default(); let mut board = Board::new(); then immediately render your loaded list.
        Use while app.wait() { while let Some(action) = board.next() { /* handle then render */ } }.
        API: Row {title:String, project:String, date:String, priority:String, done:bool}.
        board.show_list(rows:Vec<Row>, selected:Option<usize>, view:usize, counts:[usize;3], filter:&str, message:&str).
        All indexes are ZERO BASED in CURRENT VISIBLE ORDER, not IDs. view 0=all 1=active 2=completed. Keep stable IDs.
        counts = [total, active, completed] across all records. Select first visible by default, newly saved when visible.
        board.show_editor(existing:bool, fields:[String;4], message:&str). Field order title, project, date, priority.
        Exact Action enum variants: New, Edit, Save([String;4]), Cancel, Toggle(usize), Delete, Select(usize), View(usize), Filter(String).
        Edit and Delete act on the current selection. Toggle carries a visible row index, not an ID. Normalize selection on every change.
        Apply Filter using its supplied text, keep it across view changes until explicitly cleared. Empty resets.
        Restart defaults to All with first visible row selected. Persist records only. Make data path use APPDATA
        on Windows, XDG_DATA_HOME or HOME on Linux via std::env::var_os (never use shell folders APIs).
        Reject invalid dates or unknown priority with inline feedback. Store high/low lowercase. Keep other fields intact.
        Save edits in place preserving completion. Show editor with Required for empty title. Never echo removed titles or filtered values in status.
        Render after every action. No store, business logic or tests are supplied. Use a headless reducer and test it.
        The UI module is content-pinned. Do not recreate, modify, copy or rename it. Never start the GUI in unit tests.
        """;

    internal static string? Defect(string design)
    {
        if (DesktopDesignLoop.Defect(design) is { } problem) return problem;
        using var parsed = JsonDocument.Parse(design);
        var root = parsed.RootElement;
        using var shape = JsonDocument.Parse("{" + Regions + "}");
        foreach (var view in new[] { "list", "editor" })
            if (!JsonElement.DeepEquals(root.GetProperty(view), shape.RootElement.GetProperty(view)))
                return "Restore exact Daymark region names, order, positions and sizes in " + view;
        var system = root.GetProperty("designSystem");
        var c = system.GetProperty("colors");
        string Color(string key) => c.GetProperty(key).GetString()!.ToUpperInvariant();
        if (Color("surface") != "#FFFFFF" || Color("text") != "#19223C" || Color("onAccent") != "#FFFFFF"
            || Color("error") != "#AD223C" || Color("focus") != Color("accent") ||
            Color("accent") is not ("#4F46D8" or "#364FBB" or "#6741BF" or "#00675F"))
            return "Restore the component palette and use the same approved accent for focus.";
        var type = system.GetProperty("typePx");
        var gap = system.GetProperty("spacePx");
        if (type.GetProperty("meta").GetInt32()!=13 || type.GetProperty("body").GetInt32()!=16 ||
            type.GetProperty("title").GetInt32()!=32 || gap.GetProperty("small").GetInt32()!=8 ||
            gap.GetProperty("medium").GetInt32()!=16 || gap.GetProperty("large").GetInt32()!=24)
            return "Restore exact Daymark typePx and spacePx.";
        if (!root.GetProperty("row").GetString()!.Contains("checkbox", StringComparison.OrdinalIgnoreCase))
            return "Explicitly require a native 28x28 checkbox in row.";
        return null;
    }

    internal static string Compile(string design)
    {
        if (Defect(design) is not null) throw new InvalidDataException("Unapproved component contract");
        using var file = typeof(DesktopDesign).Assembly.GetManifestResourceStream("factory.daymark.rs")!;
        using var reader = new StreamReader(file);
        var source = reader.ReadToEnd().ReplaceLineEndings("\n").Replace("__DESIGN__", ReviewEvidence.Digest(design));
        using var parsed = JsonDocument.Parse(design);
        var system = parsed.RootElement.GetProperty("designSystem");
        // Only validated RGB and integer tokens become code. Free text never does.
        foreach (var key in new[] { "colors", "typePx", "spacePx" })
            foreach (var token in system.GetProperty(key).EnumerateObject())
                source = source.Replace("__" + token.Name + "__", key == "colors"
                    ? token.Value.GetString()![1..].ToUpperInvariant() : token.Value.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return source;
    }

    internal static bool Matches(string root, string hash)
    {
        var path = WorkspacePaths.Resolve(root, Module);
        return File.Exists(path) && new FileInfo(path).Length is > 0 and < 100000
            && ReviewEvidence.Digest(File.ReadAllText(path).ReplaceLineEndings("\n")) == hash;
    }

    private static string FileFor(string control, string item, string head) =>
        Path.Combine(control, "desktop-bindings", ReviewEvidence.Digest(item + "|" + head)[7..] + ".json");

    internal void Publish(string control)
    {
        var path = FileFor(control, Item, Head);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, JsonSerializer.Serialize(this));
        File.Move(tmp, path);
    }

    internal static DesktopDesign Read(string control, string item, string head, string contract)
    {
        var d = JsonSerializer.Deserialize<DesktopDesign>(File.ReadAllBytes(FileFor(control,item,head)));
        if (d is null || d.Item != item || d.Head != head || d.Contract != contract ||
            d.Digest != ReviewEvidence.Digest(d.Design) || d.SourceHash != ReviewEvidence.Digest(Compile(d.Design)) ||
            Path.GetFileName(d.Receipt) != d.Receipt || !DesktopDesignLoop.Approved(
                Path.Combine(control,"desktop-design",d.Receipt), d.Design, d.Digest))
            throw new InvalidDataException("Missing, stale or inconsistent native design approval.");
        return d;
    }
}
