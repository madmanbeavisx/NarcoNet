package apply

import "testing"

// A killed run leaves both kinds of scratch behind, and the next start is what clears them.
func TestSweepTransientRemovesBothKinds(t *testing.T) {
	applier, root := newInstall(t)

	write(t, root, "BepInEx/plugins/AnyMod.dll", "keep me")
	write(t, root, "BepInEx/plugins/AnyMod.dll.narconet_old", "renamed aside")
	write(t, root, "BepInEx/plugins/.AnyMod.dll.abc123.narconet_part", "half a download")
	write(t, root, "BepInEx/plugins/deep/nested/Other.dll.narconet_part", "half a download")

	swept, err := applier.SweepTransient([]string{"BepInEx/plugins"})
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}

	if swept != 3 {
		t.Errorf("swept %d, want 3", swept)
	}

	for _, gone := range []string{
		"BepInEx/plugins/AnyMod.dll.narconet_old",
		"BepInEx/plugins/.AnyMod.dll.abc123.narconet_part",
		"BepInEx/plugins/deep/nested/Other.dll.narconet_part",
	} {
		if exists(root, gone) {
			t.Errorf("%s should have been swept", gone)
		}
	}

	if !exists(root, "BepInEx/plugins/AnyMod.dll") {
		t.Error("the installed file must survive the sweep")
	}
}

func TestSweepTransientIgnoresAMissingSyncPath(t *testing.T) {
	applier, _ := newInstall(t)

	if _, err := applier.SweepTransient([]string{"BepInEx/plugins"}); err != nil {
		t.Errorf("a sync path the client does not have yet is not an error: %v", err)
	}
}

func TestSweepTransientRefusesASyncPathOutsideTheInstall(t *testing.T) {
	applier, _ := newInstall(t)

	if _, err := applier.SweepTransient([]string{"../.."}); err == nil {
		t.Error("expected a refusal for a sync path that leaves the install")
	}
}
