//go:build windows

package apply

const OwnershipSupported = false

func chownPath(string, int, int) error {
	return nil
}

func currentIDs() (uid, gid int) { return -1, -1 }

func inGroup(int) bool { return false }
