package main

import (
	"os"
	"strings"
)

// The knobs that say an unprivileged user namespace will be refused, and the value that means it.
var namespaceRestrictions = map[string]string{
	// Ubuntu 24.04 and later, via AppArmor. On by default.
	"/proc/sys/kernel/apparmor_restrict_unprivileged_userns": "1",
	// Debian's older switch, and some hardened kernels.
	"/proc/sys/kernel/unprivileged_userns_clone": "0",
}

// allowWebViewToStart turns off webkit's sandbox where the kernel will not let it run.
//
// Webkit isolates its web process with bubblewrap, which needs an unprivileged user namespace.
// Ubuntu 24.04 denies those to unconfined programs, so on a stock Ubuntu the window dies before its
// first paint with "bwrap: setting up uid map: Permission denied" — and a person downloading an
// AppImage is running exactly such a program.
//
// Only where it cannot work. Where the kernel allows the namespace the sandbox stays on, because it
// is what stands between a flaw in webkit and the rest of the machine. What it guards here is
// narrow — the webview loads only the assets compiled into this binary, and talks to one server the
// person already trusts — which is why trading it for the window starting at all is the right way
// round, and why it is not traded anywhere it is not needed.
func allowWebViewToStart() {
	for path, value := range namespaceRestrictions {
		content, err := os.ReadFile(path) //nolint:gosec // a fixed list of proc paths
		if err != nil {
			continue
		}

		if strings.TrimSpace(string(content)) == value {
			_ = os.Setenv("WEBKIT_DISABLE_SANDBOX_THIS_IS_DANGEROUS", "1")

			return
		}
	}
}
