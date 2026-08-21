//go:build !windows

package apply

import "os"

// OwnershipSupported is false where files have no POSIX owner, and the whole feature reads as
// "not configured" rather than failing per file.
const OwnershipSupported = true

func chownPath(path string, uid, gid int) error {
	return os.Chown(path, uid, gid)
}
