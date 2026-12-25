package compat

import "testing"

// Which plugins are never worth reporting as absent. The archive-level filtering around this is
// covered from outside; this is the list itself.
func TestWhatAClientHasWhateverTheServerServes(t *testing.T) {
	for _, guid := range []string{
		"com.sptushonka.core",
		"com.sptushonka.custom",
		"com.sptushonka.singleplayer",
		"com.sptushonka.debugging",
		"com.SPT.core",
		"com.SPT.custom",
		"com.SPT.singleplayer",
		"com.SPT.debugging",
		"com.madmanbeavis.narconet",
		"com.madmanbeavis.narconet.client",
	} {
		if !alwaysPresent(guid) {
			t.Errorf("%q sits under a path excluded from sync and would read as missing", guid)
		}
	}
}

func TestGuidsAreMatchedWithoutRegardToCase(t *testing.T) {
	// The casing a mod author writes is theirs; nothing normalises it on the way here.
	if !alwaysPresent("COM.spt.Core") {
		t.Error("casing decided the answer")
	}
}

func TestAnotherModsPluginIsNotAssumedPresent(t *testing.T) {
	for _, guid := range []string{"com.fika.core", "com.SPT.core.extras", "", "narconet"} {
		if alwaysPresent(guid) {
			t.Errorf("%q is another mod's business", guid)
		}
	}
}
