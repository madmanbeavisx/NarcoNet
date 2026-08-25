//go:build !linux

package main

// Only webkit on linux sandboxes with bubblewrap; the Windows webview does not.
func allowWebViewToStart() {}
