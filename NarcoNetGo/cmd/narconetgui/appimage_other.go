//go:build !linux

package main

// Only the linux build ships as an AppImage.
func useBundledWebKit() {}
