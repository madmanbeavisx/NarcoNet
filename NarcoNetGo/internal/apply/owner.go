package apply

import (
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

// Environment variables an Owner is read from, in the order they win.
const (
	// ChownEnv is NarcoNet's own, for an install whose PUID/PGID mean something else.
	ChownEnv = "NARCONET_CHOWN"

	// PUIDEnv and PGIDEnv are the container convention: the SPT server image reads them, and a
	// compose file that sets them for the server has already said who should own the files.
	PUIDEnv = "PUID"
	PGIDEnv = "PGID"
)

// Owner is who created files belong to.
//
// A headless container runs the game as root, so everything it writes into a bind mount lands as
// root on the host. The game's own files are beyond reach — they are written by wine — but this
// process is native, so what NarcoNet creates can at least be handed over.
//
// Either half may be Keep, which leaves that half as it is, exactly as chown(2) does with -1.
type Owner struct {
	UID int
	GID int
}

// Keep leaves one half of the ownership alone.
const Keep = -1

func (o Owner) String() string {
	switch {
	case o.UID == Keep:
		return fmt.Sprintf(":%d", o.GID)
	case o.GID == Keep:
		return strconv.Itoa(o.UID)
	default:
		return fmt.Sprintf("%d:%d", o.UID, o.GID)
	}
}

// ParseOwner reads a "uid:gid" spec. Either half may be left out — "1022" sets only the user,
// ":1022" only the group.
func ParseOwner(spec string) (*Owner, error) {
	trimmed := strings.TrimSpace(spec)
	if trimmed == "" {
		return nil, nil
	}

	user, group, split := strings.Cut(trimmed, ":")

	owner := Owner{UID: Keep, GID: Keep}

	var err error
	if owner.UID, err = parseID(user); err != nil {
		return nil, fmt.Errorf("%q is not a uid:gid: %w", spec, err)
	}

	if split {
		if owner.GID, err = parseID(group); err != nil {
			return nil, fmt.Errorf("%q is not a uid:gid: %w", spec, err)
		}
	}

	if owner.UID == Keep && owner.GID == Keep {
		return nil, nil
	}

	return &owner, nil
}

func parseID(value string) (int, error) {
	trimmed := strings.TrimSpace(value)
	if trimmed == "" {
		return Keep, nil
	}

	id, err := strconv.Atoi(trimmed)
	if err != nil {
		return Keep, err
	}

	if id < 0 {
		return Keep, fmt.Errorf("%q is negative", value)
	}

	return id, nil
}

// OwnerFromEnv works out who created files should belong to, from NARCONET_CHOWN or from the
// PUID/PGID a container already sets. Nil means "leave it to the process", which is every install
// that is not a container, and every platform without POSIX ownership.
func OwnerFromEnv(lookup func(string) string) (*Owner, error) {
	if !OwnershipSupported {
		return nil, nil
	}

	if owner, err := ParseOwner(lookup(ChownEnv)); owner != nil || err != nil {
		return owner, err
	}

	return ParseOwner(lookup(PUIDEnv) + ":" + lookup(PGIDEnv))
}

// own hands one path over, if this run was told to. A failure is recorded once and does not stop the
// sync: the file is written either way, and a whole run reporting the same "operation not permitted"
// per file would bury everything else.
func (a *Applier) own(path string) {
	if a.Owner == nil {
		return
	}

	if err := chownPath(path, a.Owner.UID, a.Owner.GID); err != nil {
		a.ownOnce.Do(func() {
			a.ownErr = fmt.Errorf("could not give %s to %s (this needs root): %w", path, a.Owner, err)
		})
	}
}

// mkdirAll creates a directory and its missing parents, handing over only what it actually created.
func (a *Applier) mkdirAll(dir string) error {
	if a.Owner == nil {
		return os.MkdirAll(dir, 0o755)
	}

	var created []string

	for current := dir; ; {
		_, err := os.Lstat(current)
		if err == nil {
			break
		}

		if !errors.Is(err, fs.ErrNotExist) {
			return err
		}

		created = append(created, current)

		parent := filepath.Dir(current)
		if parent == current {
			break
		}

		current = parent
	}

	if err := os.MkdirAll(dir, 0o755); err != nil {
		return err
	}

	for _, directory := range created {
		a.own(directory)
	}

	return nil
}

// ownershipProblem is the one ownership failure worth reporting, or empty when there was none.
func (a *Applier) ownershipProblem() []string {
	if a.ownErr == nil {
		return nil
	}

	return []string{a.ownErr.Error()}
}
