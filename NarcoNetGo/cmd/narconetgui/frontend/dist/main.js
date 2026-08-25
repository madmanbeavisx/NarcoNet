// The port bridge. Elm asks for something by name, Go answers, the reply goes back tagged with the
// name it was asked under — so a new call costs a case here and nothing else.
import { NarcoNetService } from "./bindings/gitlab.com/flir063-spt/narconet/narconetgo/cmd/narconetgui/index.js";

const app = Elm.Main.init({ node: document.getElementById("app") });

const calls = {
  mods: () => NarcoNetService.Mods(),
  server: () => NarcoNetService.Server(),
};

app.ports.toGo.subscribe(async ({ request }) => {
  const call = calls[request];

  if (!call) {
    app.ports.fromGo.send({ reply: request, error: `no such request: ${request}` });
    return;
  }

  try {
    app.ports.fromGo.send({ reply: request, value: await call() });
  } catch (error) {
    // Whatever Go failed at is the useful part; a bare "request failed" is not.
    app.ports.fromGo.send({ reply: request, error: String(error?.message ?? error) });
  }
});
