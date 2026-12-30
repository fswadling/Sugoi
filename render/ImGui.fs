module ImGui

// Minimal P/Invoke binding to cimgui's C API (`ig*` functions). This is
// intentionally small — just what the current demo/editor needs — and should be
// grown as widgets are required (see native/ and docs for the rationale).
//
// Every boolean return and boolean/byref parameter is annotated `UnmanagedType.I1`: the C++ ABI
// uses a one-byte bool, whereas .NET's default Boolean marshalling reads/writes a four-byte BOOL
// (garbage upper bytes otherwise make idle `isItemDeactivatedAfterEdit`/`dragFloat` return true).

open System.Runtime.InteropServices

// ImGuiDockNodeFlags_PassthruCentralNode (1 << 3): the central node is
// transparent so the 3D viewport drawn behind ImGui shows through it.
// (NoDockingOverCentralNode is 1 << 2 — don't confuse the two.)
let passthruCentralNode = 8

// ImGuiInputTextFlags for the Inspector's name field (values from cimgui.h):
// submitting the field reports true, and opening it selects the existing text so
// typing replaces the name in one gesture.
let enterReturnsTrue = 1 <<< 6
let autoSelectAll = 1 <<< 12

// cimgui's `ImVec2_c` (see native/cimgui/cimgui.h): a blittable 8-byte pair of
// floats passed by value into widget calls.
[<Struct>]
type ImVec2 =
    val mutable x : float32
    val mutable y : float32
    new (x: float32, y: float32) = { x = x; y = y }

[<DllImport("cimgui", EntryPoint = "igCreateContext", CallingConvention = CallingConvention.Cdecl)>]
extern nativeint createContext(nativeint sharedFontAtlas)

[<DllImport("cimgui", EntryPoint = "igDestroyContext", CallingConvention = CallingConvention.Cdecl)>]
extern void destroyContext(nativeint ctx)

// The current context's ImGuiIO pointer (cimgui's igGetIO_Nil): headless frames set
// DisplaySize/DeltaTime/RendererHasTextures through it.
[<DllImport("cimgui", EntryPoint = "igGetIO_Nil", CallingConvention = CallingConvention.Cdecl)>]
extern nativeint getIO()

[<DllImport("cimgui", EntryPoint = "igGetCurrentContext", CallingConvention = CallingConvention.Cdecl)>]
extern nativeint currentContext()

[<DllImport("cimgui", EntryPoint = "igClearActiveID", CallingConvention = CallingConvention.Cdecl)>]
extern void clearActiveIDRaw()

/// Clear the active widget interaction when a context exists (cimgui's igClearActiveID is not
/// context-safe). Cancelling a shader gesture uses this so the still-held mouse cannot keep driving
/// the old widget or commit it on release.
let cancelActiveInteraction () : unit =
    if currentContext() <> nativeint 0 then
        clearActiveIDRaw()

[<DllImport("cimgui", EntryPoint = "igGetItemRectMin", CallingConvention = CallingConvention.Cdecl)>]
extern ImVec2 getItemRectMin()

[<DllImport("cimgui", EntryPoint = "igGetItemRectMax", CallingConvention = CallingConvention.Cdecl)>]
extern ImVec2 getItemRectMax()

[<DllImport("cimgui", EntryPoint = "igGetStyle", CallingConvention = CallingConvention.Cdecl)>]
extern nativeint getStyle()

[<DllImport("cimgui", EntryPoint = "igNewFrame", CallingConvention = CallingConvention.Cdecl)>]
extern void newFrame()

[<DllImport("cimgui", EntryPoint = "igRender", CallingConvention = CallingConvention.Cdecl)>]
extern void render()

[<DllImport("cimgui", EntryPoint = "igGetDrawData", CallingConvention = CallingConvention.Cdecl)>]
extern nativeint getDrawData()

[<DllImport("cimgui", EntryPoint = "igShowDemoWindow", CallingConvention = CallingConvention.Cdecl)>]
extern void showDemoWindow(nativeint pOpen)

[<DllImport("cimgui", EntryPoint = "igBegin", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool beginWindow(string name, nativeint pOpen, int flags)

[<DllImport("cimgui", EntryPoint = "igEnd", CallingConvention = CallingConvention.Cdecl)>]
extern void endWindow()

[<DllImport("cimgui", EntryPoint = "igBeginChild_Str", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool beginChild(string strId, ImVec2 size, int childFlags, int windowFlags)

[<DllImport("cimgui", EntryPoint = "igEndChild", CallingConvention = CallingConvention.Cdecl)>]
extern void endChild()

[<DllImport("cimgui", EntryPoint = "igButton", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool button(string label, ImVec2 size)

[<DllImport("cimgui", EntryPoint = "igSmallButton", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool smallButton(string label)

[<DllImport("cimgui", EntryPoint = "igCheckbox", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool checkbox(string label, [<MarshalAs(UnmanagedType.I1)>] bool& v)

[<DllImport("cimgui", EntryPoint = "igSameLine", CallingConvention = CallingConvention.Cdecl)>]
extern void sameLine(float32 offsetFromStartX, float32 spacing)

[<DllImport("cimgui", EntryPoint = "igText", CallingConvention = CallingConvention.Cdecl)>]
extern void text(string fmt)

// `igText` is variadic, so a dynamic string containing `%` is reinterpreted. This binding takes
// the string and an explicit end pointer (spec 098, F-01); the wrapper always passes `null`.
module private Native =
    [<DllImport("cimgui", EntryPoint = "igTextUnformatted", CallingConvention = CallingConvention.Cdecl)>]
    extern void textUnformatted(string text, nativeint textEnd)

/// Draw `text` without interpreting it as a printf format. Every dynamic string uses this; the
/// variadic `text` remains for compile-time literals only.
let textUnformatted (text: string) : unit =
    Native.textUnformatted(text, System.IntPtr.Zero)

[<DllImport("cimgui", EntryPoint = "igPushTextWrapPos", CallingConvention = CallingConvention.Cdecl)>]
extern void pushTextWrapPos(float32 wrapLocalPosX)

[<DllImport("cimgui", EntryPoint = "igPopTextWrapPos", CallingConvention = CallingConvention.Cdecl)>]
extern void popTextWrapPos()

[<DllImport("cimgui", EntryPoint = "igSeparator", CallingConvention = CallingConvention.Cdecl)>]
extern void separator()

[<DllImport("cimgui", EntryPoint = "igCollapsingHeader_TreeNodeFlags", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool collapsingHeader(string label, int flags)

[<DllImport("cimgui", EntryPoint = "igTreeNodeEx_Str", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool treeNodeEx(string label, int flags)

[<DllImport("cimgui", EntryPoint = "igTreePop", CallingConvention = CallingConvention.Cdecl)>]
extern void treePop()

let treeNodeSelected = 1 <<< 0
let treeNodeNoTreePushOnOpen = 1 <<< 3
let treeNodeDefaultOpen = 1 <<< 5
let treeNodeOpenOnArrow = 1 <<< 7
let treeNodeLeaf = 1 <<< 8

[<DllImport("cimgui", EntryPoint = "igIndent", CallingConvention = CallingConvention.Cdecl)>]
extern void indent(float32 width)

[<DllImport("cimgui", EntryPoint = "igUnindent", CallingConvention = CallingConvention.Cdecl)>]
extern void unindent(float32 width)

[<DllImport("cimgui", EntryPoint = "igDockSpaceOverViewport", CallingConvention = CallingConvention.Cdecl)>]
extern uint32 dockSpaceOverViewport(uint32 dockspaceId, nativeint viewport, int flags, nativeint windowClass)

[<DllImport("cimgui", EntryPoint = "cimgui_enable_docking", CallingConvention = CallingConvention.Cdecl)>]
extern void enableDocking()

[<DllImport("cimgui", EntryPoint = "cimgui_setup_dock_layout", CallingConvention = CallingConvention.Cdecl)>]
extern void setupDockLayout(uint32 dockspaceId)

[<DllImport("cimgui", EntryPoint = "igBeginMainMenuBar", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool beginMainMenuBar()

[<DllImport("cimgui", EntryPoint = "igEndMainMenuBar", CallingConvention = CallingConvention.Cdecl)>]
extern void endMainMenuBar()

[<DllImport("cimgui", EntryPoint = "igBeginMenu", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool beginMenu(string label, [<MarshalAs(UnmanagedType.I1)>] bool enabled)

[<DllImport("cimgui", EntryPoint = "igEndMenu", CallingConvention = CallingConvention.Cdecl)>]
extern void endMenu()

[<DllImport("cimgui", EntryPoint = "igMenuItem_Bool", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool menuItem(string label, string shortcut, [<MarshalAs(UnmanagedType.I1)>] bool selected, [<MarshalAs(UnmanagedType.I1)>] bool enabled)

[<DllImport("cimgui", EntryPoint = "cimgui_want_text_input", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool wantTextInput()

[<DllImport("cimgui", EntryPoint = "cimgui_set_window_focus", CallingConvention = CallingConvention.Cdecl)>]
extern void setWindowFocus(string name)

// Push a style colour, packed as an `ImU32` (cimgui's igPushStyleColor_U32). `ImGuiCol_Text` is 0.
[<DllImport("cimgui", EntryPoint = "igPushStyleColor_U32", CallingConvention = CallingConvention.Cdecl)>]
extern void pushStyleColorU32(int idx, uint32 col)

// Pop `count` pushed style colours (cimgui's igPopStyleColor).
[<DllImport("cimgui", EntryPoint = "igPopStyleColor", CallingConvention = CallingConvention.Cdecl)>]
extern void popStyleColor(int count)

[<DllImport("cimgui", EntryPoint = "cimgui_is_window_active", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool isWindowActive(string name)

// True when a window with the given name is docked. Context-safe (false with no current context).
[<DllImport("cimgui", EntryPoint = "cimgui_is_window_docked", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool isWindowDocked(string name)

// True while any ImGui control has captured the mouse (io.WantCaptureMouse).
// Context-safe (false with no current context).
[<DllImport("cimgui", EntryPoint = "cimgui_want_capture_mouse", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool wantCaptureMouse()

// Main viewport (window) size in display pixels (io.DisplaySize). Context-safe
// ((0, 0) with no current context).
[<DllImport("cimgui", EntryPoint = "cimgui_display_size", CallingConvention = CallingConvention.Cdecl)>]
extern ImVec2 displaySize()

// A single-line text field over a caller-owned NUL-terminated UTF-8 buffer
// (cimgui's igInputText). Returns true while the field is being edited.
[<DllImport("cimgui", EntryPoint = "igInputText", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool inputText(string label, byte[] buf, unativeint bufSize, int flags, nativeint callback, nativeint userData)

// True for the frame in which the last item was deactivated after its value was
// edited (cimgui's igIsItemDeactivatedAfterEdit). Read immediately after the widget;
// merely focusing and leaving a field without editing does not set it.
[<DllImport("cimgui", EntryPoint = "igIsItemDeactivatedAfterEdit", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool isItemDeactivatedAfterEdit()

// True for the frame the last item was clicked with the given mouse button
// (cimgui's igIsItemClicked; 0 is the left button).
[<DllImport("cimgui", EntryPoint = "igIsItemClicked", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool isItemClicked(int mouseButton)

// True while the last item is the active one (cimgui's igIsItemActive), i.e. it still has
// the keyboard or mouse focus, so an edit of it may be in progress. Read straight after the
// widget, like `isItemDeactivatedAfterEdit`.
[<DllImport("cimgui", EntryPoint = "igIsItemActive", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool isItemActive()

// True for the frame a popup (or child) window first appears (cimgui's igIsWindowAppearing): a filtered combo
// uses it to clear its filter and focus the filter field each time the dropdown opens.
[<DllImport("cimgui", EntryPoint = "igIsWindowAppearing", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool isWindowAppearing()

// Focus the *next* widget drawn (cimgui's igSetKeyboardFocusHere), so an opened combo's filter field takes
// typing without a click.
[<DllImport("cimgui", EntryPoint = "igSetKeyboardFocusHere", CallingConvention = CallingConvention.Cdecl)>]
extern void setKeyboardFocusHere(int offset)

// Show the keyboard-nav cursor (cimgui's igSetNavCursorVisible). A mouse click hides it and clears the active
// item, which sends the next Tab back to the first widget; a structural edit re-shows it so Tab resumes from the
// restored focus rather than restarting at the top.
[<DllImport("cimgui", EntryPoint = "igSetNavCursorVisible", CallingConvention = CallingConvention.Cdecl)>]
extern void setNavCursorVisible([<MarshalAs(UnmanagedType.I1)>] bool visible)

// A draggable float field over a caller-owned value (cimgui's igDragFloat). Returns true
// while the value is being dragged; a caller wanting one commit per drag reads
// `isItemDeactivatedAfterEdit` straight after it.
[<DllImport("cimgui", EntryPoint = "igDragFloat", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool dragFloat(string label, float32& v, float32 speed, float32 min, float32 max, string format, int flags)

// A draggable whole-number field over a caller-owned value (cimgui's igDragInt). Returns true
// while the value is being dragged; a caller wanting one commit per drag reads
// `isItemDeactivatedAfterEdit` straight after it.
[<DllImport("cimgui", EntryPoint = "igDragInt", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool dragInt(string label, int& v, float32 speed, int min, int max, string format, int flags)

// A bounded slider over a caller-owned value (cimgui's igSliderFloat). Returns true while the value is
// being dragged; the write is in place.
[<DllImport("cimgui", EntryPoint = "igSliderFloat", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool sliderFloat(string label, float32& v, float32 min, float32 max, string format, int flags)

// A colour edit widget over a caller-owned `float[3]` (cimgui's igColorEdit3). The array marshals
// as a writable pointer, as `inputText`'s byte buffer does. Returns true while the colour is being
// edited; a caller wanting one commit per edit reads `isItemDeactivatedAfterEdit` straight after it.
[<DllImport("cimgui", EntryPoint = "igColorEdit3", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool colorEdit3(string label, float32[] col, int flags)

// Visually disable (and block) the widgets drawn between these two calls.
[<DllImport("cimgui", EntryPoint = "igBeginDisabled", CallingConvention = CallingConvention.Cdecl)>]
extern void beginDisabled([<MarshalAs(UnmanagedType.I1)>] bool disabled)

[<DllImport("cimgui", EntryPoint = "igEndDisabled", CallingConvention = CallingConvention.Cdecl)>]
extern void endDisabled()

// A tooltip attached to the last item submitted (cimgui's igSetItemTooltip). Bound like `text`: the underlying
// call is variadic, so a literal format string is passed. It uses ImGui's default tooltip hover flags, which
// allow a disabled item, so a control disabled with `beginDisabled` can still explain itself (spec 095).
[<DllImport("cimgui", EntryPoint = "igSetItemTooltip", CallingConvention = CallingConvention.Cdecl)>]
extern void setItemTooltip(string text)

// Push/pop an ID onto ImGui's ID stack (cimgui's igPushID_Str / igPopID). Widgets are keyed by
// their label plus this stack, so the cast panel pushes a member's name and then the look's before
// drawing a row: both repeat — the look labels under every member, and a row's own widgets under
// each of a member's looks — and without this they would share one ID.
[<DllImport("cimgui", EntryPoint = "igPushID_Str", CallingConvention = CallingConvention.Cdecl)>]
extern void pushId(string strId)

[<DllImport("cimgui", EntryPoint = "igPopID", CallingConvention = CallingConvention.Cdecl)>]
extern void popId()

// A drop-down over a caller-supplied preview (cimgui's igBeginCombo). Returns true while the popup
// is open, in which case the caller draws `selectableBool` items and calls `endCombo`. The label is
// what the widget is keyed by, and an empty preview draws nothing where the current value goes.
[<DllImport("cimgui", EntryPoint = "igBeginCombo", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool beginCombo(string label, string previewValue, int flags)

// An action popup: `openPopup` is called by the item that opens it (a button), and the caller draws
// `menuItem` rows between `beginPopup` and `endPopup`. An action menu uses this rather than a combo, so
// adding an action adds a row rather than another button.
[<DllImport("cimgui", EntryPoint = "igOpenPopup_Str", CallingConvention = CallingConvention.Cdecl)>]
extern void openPopup(string strId, int popupFlags)

[<DllImport("cimgui", EntryPoint = "igBeginPopup", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool beginPopup(string strId, int flags)

[<DllImport("cimgui", EntryPoint = "igEndPopup", CallingConvention = CallingConvention.Cdecl)>]
extern void endPopup()

[<DllImport("cimgui", EntryPoint = "igEndCombo", CallingConvention = CallingConvention.Cdecl)>]
extern void endCombo()

// Close the popup the current window is in (cimgui's igCloseCurrentPopup): a filtered combo uses it when Enter
// takes the top match, so the dropdown dismisses like a click would.
[<DllImport("cimgui", EntryPoint = "igCloseCurrentPopup", CallingConvention = CallingConvention.Cdecl)>]
extern void closeCurrentPopup()

// A selectable row (cimgui's igSelectable_Bool), returning true when it is clicked. `selected`
// marks the row as the current value; `size` of (0, 0) spans the available width.
[<DllImport("cimgui", EntryPoint = "igSelectable_Bool", CallingConvention = CallingConvention.Cdecl)>]
[<return: MarshalAs(UnmanagedType.I1)>]
extern bool selectableBool(string label, [<MarshalAs(UnmanagedType.I1)>] bool selected, int flags, ImVec2 size)

// ── shared editor helpers (spec 098 T068) ──

/// Decode a NUL-terminated UTF-8 edit buffer to a string.
let bufferText (buffer: byte[]) : string =
    let zero = System.Array.IndexOf(buffer, 0uy)
    let length = if zero < 0 then buffer.Length else zero
    if length = 0 then "" else System.Text.Encoding.UTF8.GetString(buffer, 0, length)

/// Seed a caller-owned NUL-terminated UTF-8 edit buffer with `text`, truncating it to at most
/// `maxChars` characters and to the buffer's byte capacity. Allocation-free: it walks the string
/// once to find the widest prefix that fits.
let seedText (buffer: byte[]) (maxChars: int) (text: string) : unit =
    let byteLimit = buffer.Length - 1
    let mutable bytes = 0
    let mutable chars = 0
    let mutable stop = false
    while not stop && chars < text.Length && chars < maxChars do
        let c = text.[chars]
        let width =
            if c < '\u0080' then 1
            elif c < '\u0800' then 2
            elif System.Char.IsHighSurrogate c && chars + 1 < text.Length && System.Char.IsLowSurrogate text.[chars + 1] then 4
            else 3
        let step = if width = 4 then 2 else 1
        if chars + step > maxChars || bytes + width > byteLimit then stop <- true
        else
            bytes <- bytes + width
            chars <- chars + step
    let count = System.Text.Encoding.UTF8.GetBytes(text, 0, chars, buffer, 0)
    buffer.[count] <- 0uy

/// A full-width selectable row with no flags.
let selectable (label: string) (selected: bool) : bool =
    selectableBool(label, selected, 0, ImVec2(0.0f, 0.0f))
