//go:build !windows

package apply

import "os"

// OwnershipSupported is false where files have no POSIX owner, and the whole feature reads as
// "not configured" rather than failing per file.
const OwnershipSupported = true

func chownPath(path string, uid, gid int) error {
	return os.Chown(path, uid, gid)
}

// currentIDs is who this process is.
func currentIDs() (uid, gid int) {
	return os.Geteuid(), os.Getegid()
}

// inGroup reports whether this process belongs to a group. Not root can still set a file's group,
// as long as it owns the file and is a member of the target group.
func inGroup(gid int) bool {
	groups, err := os.Getgroups()
	if err != nil {
		return false
	}

	for _, member := range groups {
		if member == gid {
			return true
		}
	}

	return false
}
