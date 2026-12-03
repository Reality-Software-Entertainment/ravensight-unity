using System.Runtime.CompilerServices;

// The package's Play Mode tests boot the component over a fake transport.
[assembly: InternalsVisibleTo("RealitySE.Ravensight.Tests")]

// The playtest hooks (pause hook, frames link, the web page's 3D view) install
// themselves and nothing in a game references them, so an IL2CPP build (WebGL,
// or a desktop player on IL2CPP) would strip this assembly whole. Keep it in
// the link; the [Preserve] hooks are its roots.
[assembly: UnityEngine.Scripting.AlwaysLinkAssembly]
