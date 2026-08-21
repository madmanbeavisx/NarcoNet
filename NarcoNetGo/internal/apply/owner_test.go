package apply

import "testing"

func TestParseOwner(t *testing.T) {
	cases := []struct {
		spec string
		want *Owner
	}{
		{"1022:1022", &Owner{UID: 1022, GID: 1022}},
		{" 1022 : 1000 ", &Owner{UID: 1022, GID: 1000}},
		{"1022", &Owner{UID: 1022, GID: Keep}},
		{"1022:", &Owner{UID: 1022, GID: Keep}},
		{":1022", &Owner{UID: Keep, GID: 1022}},
		{"0:0", &Owner{UID: 0, GID: 0}},

		// Nothing to do, rather than an error: this is what an unset PUID/PGID pair looks like.
		{"", nil},
		{":", nil},
	}

	for _, test := range cases {
		owner, err := ParseOwner(test.spec)
		if err != nil {
			t.Errorf("ParseOwner(%q): %v", test.spec, err)
			continue
		}

		switch {
		case test.want == nil && owner != nil:
			t.Errorf("ParseOwner(%q) = %v, want nothing", test.spec, owner)
		case test.want != nil && owner == nil:
			t.Errorf("ParseOwner(%q) = nothing, want %v", test.spec, test.want)
		case test.want != nil && *owner != *test.want:
			t.Errorf("ParseOwner(%q) = %v, want %v", test.spec, owner, test.want)
		}
	}
}

func TestParseOwnerRejectsNonsense(t *testing.T) {
	for _, spec := range []string{"root", "1022:tarkov", "-1", "1022:-1", "1o22"} {
		if _, err := ParseOwner(spec); err == nil {
			t.Errorf("ParseOwner(%q) should have failed", spec)
		}
	}
}

func TestOwnerFromEnv(t *testing.T) {
	if !OwnershipSupported {
		t.Skip("files have no owner on this platform")
	}

	environment := func(values map[string]string) func(string) string {
		return func(key string) string { return values[key] }
	}

	// NARCONET_CHOWN wins: an install whose PUID/PGID mean something else needs a way to say so.
	owner, err := OwnerFromEnv(environment(map[string]string{
		ChownEnv: "1500:1500",
		PUIDEnv:  "1022",
		PGIDEnv:  "1022",
	}))
	if err != nil || owner == nil || *owner != (Owner{UID: 1500, GID: 1500}) {
		t.Errorf("NARCONET_CHOWN should win, got %v (%v)", owner, err)
	}

	// The container convention, which a compose file has usually set already.
	owner, err = OwnerFromEnv(environment(map[string]string{PUIDEnv: "1022", PGIDEnv: "1000"}))
	if err != nil || owner == nil || *owner != (Owner{UID: 1022, GID: 1000}) {
		t.Errorf("PUID/PGID should be read, got %v (%v)", owner, err)
	}

	// Half of it is still worth acting on.
	owner, err = OwnerFromEnv(environment(map[string]string{PGIDEnv: "1000"}))
	if err != nil || owner == nil || *owner != (Owner{UID: Keep, GID: 1000}) {
		t.Errorf("PGID alone should set the group, got %v (%v)", owner, err)
	}

	// Nothing set is the ordinary case: leave ownership to the process.
	if owner, err = OwnerFromEnv(environment(nil)); err != nil || owner != nil {
		t.Errorf("an empty environment should ask for nothing, got %v (%v)", owner, err)
	}
}
