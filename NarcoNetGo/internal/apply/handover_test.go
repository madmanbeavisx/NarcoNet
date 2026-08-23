//go:build !windows

package apply

import (
	"os"
	"testing"
)

// Ownership only ever needed setting because the container runs as root while the install belongs to
// someone else. The day it runs as that someone instead, there is nothing to do — and nothing it
// could do, since giving a file away is root's privilege. Both of those have to be silence, not a
// failed chown on every file.
func TestNothingToHandOverWhenWeAreAlreadyThatUser(t *testing.T) {
	uid, gid := os.Geteuid(), os.Getegid()

	for _, owner := range []Owner{
		{UID: uid, GID: gid},
		{UID: uid, GID: Keep},
		{UID: Keep, GID: gid},
	} {
		if got := Wanted(owner); got != HandoverAlready {
			t.Errorf("Wanted(%v) = %v, want HandoverAlready — that is who we already are", owner, got)
		}
	}
}

func TestHandoverToSomeoneElseNeedsRoot(t *testing.T) {
	// A uid we are definitely not. Root can do it; anyone else cannot, and should be told once
	// rather than failing per file.
	stranger := Owner{UID: os.Geteuid() + 1, GID: os.Getegid() + 1}

	got := Wanted(stranger)

	if os.Geteuid() == 0 {
		if got != HandoverNeeded {
			t.Errorf("Wanted(%v) = %v, want HandoverNeeded when running as root", stranger, got)
		}

		return
	}

	if got != HandoverImpossible {
		t.Errorf("Wanted(%v) = %v, want HandoverImpossible when not root", stranger, got)
	}
}

// Not root can still set the group of a file it owns, to a group it belongs to.
func TestGroupOnlyHandoverIsPossibleWithoutRoot(t *testing.T) {
	groups, err := os.Getgroups()
	if err != nil {
		t.Skipf("cannot read supplementary groups: %v", err)
	}

	var other int
	for _, gid := range groups {
		if gid != os.Getegid() {
			other = gid
			break
		}
	}

	if other == 0 {
		t.Skip("this account is in no group other than its primary one")
	}

	if got := Wanted(Owner{UID: Keep, GID: other}); got != HandoverNeeded {
		t.Errorf("Wanted(group %d) = %v, want HandoverNeeded — we are a member of it", other, got)
	}
}

func TestWhoamiNamesThisProcess(t *testing.T) {
	if got, want := Whoami(), (Owner{UID: os.Geteuid(), GID: os.Getegid()}).String(); got != want {
		t.Errorf("Whoami() = %q, want %q", got, want)
	}
}
