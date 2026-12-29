module CueView

// The cue tree's row model and per-surface cache. `Row` lives here (rather than in
// `editor/CueTree.fs`) so `EditorState` can own the cache while `CueTree` stays free of
// `EditorState`; the pure row builder remains in `CueTree`.

open System.Collections.Generic
open Cue

/// One row: where the node is, how far it is indented, what it says, and whether it may be changed.
///
/// A path is a node's identity — a cue value carries no ids — so `[]` is the root and a child index follows
/// the constructor's own order (`children`). Positional identity is why an edit that moves a sibling is
/// followed by the panel moving its selection rather than trusting the path to still mean the same node.
[<Struct>]
type Row =
    { Path : int list
      Depth : int
      Label : string
      Locked : bool
      // The branch a label row names (`"then"` / `"else"`) and `""` for an ordinary node row. A label row is
      // shown above its branch to tell an `If`'s two branches apart; it carries no node, so it is never selectable
      // and `Path` is only its branch's own path.
      Branch : string }

/// One cached model per drawing surface (`"cue"`, `"triggercue"`), so the Cue panel and a
/// trigger's inline editor never evict each other.
type Cache = Dictionary<string, Cue * Row list>

let createCache () : Cache = Dictionary()

/// Working values for the cue editor's numeric drag widgets, keyed by widget id. Retained across
/// frames while a drag is live so ImGui's accumulator is not reset from the committed cue value.
type NumberCache = Dictionary<string, float32>

let createNumberCache () : NumberCache = Dictionary()
