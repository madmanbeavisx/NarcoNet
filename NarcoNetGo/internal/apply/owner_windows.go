//go:build windows

package apply

const OwnershipSupported = false

func chownPath(string, int, int) error {
	return nil
}
