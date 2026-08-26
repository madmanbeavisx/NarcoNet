// The port bridge. Elm asks for something by name, Go answers, the reply goes back tagged with the
// name it was asked under — so a new call costs a case here and nothing else.
import { NarcoNetService } from "./bindings/gitlab.com/flir063-spt/narconet/narconetgo/cmd/narconetgui/index.js";
import { Events } from "/wails/runtime.js";

const app = Elm.Main.init({ node: document.getElementById("app") });

// Each takes the request object, so a call that needs an argument reads the field it needs.
const calls = {
  mods: () => NarcoNetService.Mods(),
  versions: ({ paths }) => NarcoNetService.Versions(paths),
  servers: () => NarcoNetService.Servers(),
  system: () => NarcoNetService.System(),
  chooseServer: ({ id }) => NarcoNetService.ChooseServer(id),
  shortcutFor: ({ id }) => NarcoNetService.ShortcutFor(id),
  makeShortcut: ({ id }) => NarcoNetService.MakeShortcut(id),
  sync: ({ dryRun }) => NarcoNetService.Sync(dryRun),
  confirmSync: ({ proceed, enforcedOnly, keepDeleted }) =>
    NarcoNetService.ConfirmSync(proceed, enforcedOnly, keepDeleted),
  server: () => NarcoNetService.Server(),
  auth: () => NarcoNetService.SignedIn(),
  signIn: ({ key }) => NarcoNetService.Authenticate(key),
  signOut: () => NarcoNetService.SignOut(),
  chooseFiles: () => NarcoNetService.Choose(),
  preflight: ({ path }) => NarcoNetService.Preflight(path),
  upload: ({ path }) => NarcoNetService.Upload(path),
  apply: ({ id }) => NarcoNetService.Apply(id),
  discard: ({ id }) => NarcoNetService.Discard(id),
};

app.ports.toGo.subscribe(async (request) => {
  const call = calls[request.request];

  // Carried through so a reply about one archive can be matched to it: several are in flight and
  // they finish in whatever order the server manages.
  const tag = { reply: request.request, path: request.path };

  if (!call) {
    app.ports.fromGo.send({ ...tag, error: `no such request: ${request.request}` });
    return;
  }

  try {
    app.ports.fromGo.send({ ...tag, value: await call(request) });
  } catch (error) {
    // Whatever Go failed at is the useful part; a bare "request failed" is not.
    app.ports.fromGo.send({ ...tag, error: String(error?.message ?? error) });
  }
});

// The webview handles a dropped file itself unless told not to — by navigating to it, which
// replaces the whole app with the contents of a zip. Refusing both events leaves the drop to GTK,
// which is what Wails listens on.
for (const name of ["dragenter", "dragover", "drop"]) {
  window.addEventListener(name, (event) => event.preventDefault(), false);
}

// An upload says how far it has got, while the call that started it is still outstanding.
Events.On("narconet:upload-progress", (event) => {
  for (const value of [event.data].flat()) {
    app.ports.fromGo.send({ reply: "uploadProgress", value });
  }
});

// A sync says what it is doing as it goes, so its commentary arrives as events while the call that
// started it is still outstanding.
Events.On("narconet:sync", (event) => {
  for (const value of [event.data].flat()) {
    app.ports.fromGo.send({ reply: "syncEvent", value });
  }
});

// Files dropped on the window arrive unasked-for, so they come as an event rather than as a reply.
Events.On("narconet:files-dropped", (event) => {
  app.ports.fromGo.send({ reply: "filesDropped", value: (event.data ?? []).flat() });
});
