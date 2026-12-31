package listing_test

import (
	"slices"
	"testing"

	"gitlab.com/flir063-spt/narconet/narconetgo/internal/api"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/fileset"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/installed"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/listing"
	"gitlab.com/flir063-spt/narconet/narconetgo/internal/syncplan"
)

// The same cases as NarcoNet.Tests/Services/ListingRulesTests.cs, since both clients work on one
// install and one record. Every step runs the rules and then the ordinary comparison.

const (
	server      = "11111111-1111-1111-1111-111111111111"
	otherServer = "22222222-2222-2222-2222-222222222222"
	plugins     = "BepInEx/plugins"
	preset      = plugins + "/SAIN/hard.json"
	tool        = plugins + "/AdminTool/Tool.dll"
	common      = plugins + "/Common.dll"
)

func always(hash string) api.ModFile { return api.ModFile{Hash: hash} }

func once(hash string, round int) api.ModFile { return api.ModFile{Hash: hash, Once: &round} }

func group(hash string) api.ModFile {
	yes := true
	return api.ModFile{Hash: hash, Group: &yes}
}

type listed map[string]api.ModFile

type install struct {
	t      *testing.T
	disk   map[string]string
	record *installed.Delivered

	// What the next sync is like. Reset after it.
	server     string
	unknown    bool
	unreadable bool
	decline    bool
}

func newInstall(t *testing.T) *install {
	t.Helper()

	return &install{t: t, disk: map[string]string{common: "c"}, record: installed.NewDelivered(), server: server}
}

func (i *install) exists(path string) bool {
	for file := range i.disk {
		if fileset.Key(file) == fileset.Key(path) {
			return true
		}
	}

	return false
}

type outcome struct{ added, updated, removed, lost []string }

func (i *install) sync(files listed) outcome {
	i.t.Helper()

	local, remote := fileset.NewByPath(), fileset.NewByPath()
	held, offered := fileset.New(), fileset.New()
	for file, hash := range i.disk {
		held.Add(file, always(hash))
	}

	offered.Add(common, always("c"))
	for file, entry := range files {
		offered.Add(file, entry)
	}

	local.Set(plugins, held)
	remote.Set(plugins, offered)

	run := listing.Run{Server: i.server, PlayerKnown: !i.unknown, Exists: i.exists}
	listing.Exclusions(nil, i.record, run)
	lost := listing.Apply(local, remote, i.record, run, !i.unreadable, []string{plugins}, nil)

	plan := syncplan.Build([]api.SyncPath{{Path: plugins}}, local, remote, syncplan.Options{GameRoot: i.t.TempDir()}).Paths[0]

	var fetched []string
	if !i.decline {
		for _, file := range append(slices.Clone(plan.Added), plan.Updated...) {
			i.disk[file] = files[file].Hash
			fetched = append(fetched, file)
		}
	}

	for _, file := range append(slices.Clone(plan.Removed), lost...) {
		delete(i.disk, file)
	}

	listing.Note(remote, fetched, i.record, run)

	i.server, i.unknown, i.unreadable, i.decline = server, false, false, false

	return outcome{plan.Added, plan.Updated, plan.Removed, lost}
}

func (i *install) expect(what string, got outcome, want outcome) {
	i.t.Helper()

	if !slices.Equal(got.added, want.added) || !slices.Equal(got.updated, want.updated) ||
		!slices.Equal(got.removed, want.removed) || !slices.Equal(got.lost, want.lost) {
		i.t.Fatalf("%s: got %+v, want %+v", what, got, want)
	}
}

func TestAFirstTimeFileIsGivenOnceAndThenThePlayers(t *testing.T) {
	i := newInstall(t)

	i.expect("a new player", i.sync(listed{preset: once("1", 1)}), outcome{added: []string{preset}})

	i.disk[preset] = "mine"
	i.expect("a changed file", i.sync(listed{preset: once("2", 1)}), outcome{})

	delete(i.disk, preset)
	i.expect("a deleted file", i.sync(listed{preset: once("2", 1)}), outcome{})

	i.expect("a higher round, deleted", i.sync(listed{preset: once("2", 2)}), outcome{added: []string{preset}})

	i.disk[preset] = "mine"
	i.expect("a higher round", i.sync(listed{preset: once("3", 3)}), outcome{updated: []string{preset}})

	i.disk[preset] = "mine again"
	i.expect("the same round again", i.sync(listed{preset: once("3", 3)}), outcome{})

	i.expect("no longer listed", i.sync(listed{}), outcome{})
	i.expect("always match now", i.sync(listed{preset: always("4")}), outcome{updated: []string{preset}})
}

func TestAPlayerWhoHasTheFileKeepsTheirs(t *testing.T) {
	i := newInstall(t)
	i.disk[preset] = "mine"

	i.expect("already there", i.sync(listed{preset: once("1", 1)}), outcome{})

	if got := i.record.RoundOf(server, preset); got != 1 {
		t.Errorf("round = %d, want 1", got)
	}
}

func TestADeclinedFileIsOfferedAgain(t *testing.T) {
	i := newInstall(t)

	i.decline = true
	i.sync(listed{preset: once("1", 1)})
	i.expect("after a decline", i.sync(listed{preset: once("1", 1)}), outcome{added: []string{preset}})
}

func TestWhatWasGivenOnceStaysThePlayersWhileTheServerDoesNotKnowThem(t *testing.T) {
	i := newInstall(t)
	i.sync(listed{preset: once("1", 1)})
	i.disk[preset] = "mine"

	i.unknown = true
	i.expect("an ordinary file for everybody else", i.sync(listed{preset: always("1")}), outcome{})
}

func TestSomeoneWhoNeverSignsInStillGetsUpdates(t *testing.T) {
	i := newInstall(t)
	i.unknown = true
	i.sync(listed{preset: once("1", 1)})

	i.unknown = true
	i.expect("always match now", i.sync(listed{preset: always("2")}), outcome{updated: []string{preset}})
}

func TestAnotherServerDoesNotDeleteWhatWasGivenOnce(t *testing.T) {
	i := newInstall(t)
	i.sync(listed{preset: once("1", 1)})
	i.disk[preset] = "mine"

	i.server = otherServer
	i.expect("a server without the file", i.sync(listed{}), outcome{})
}

func TestExclusionsOfAGroupHoldWhileTheServerDoesNotKnowThePlayer(t *testing.T) {
	record := installed.NewDelivered()
	known, unknown := listing.Run{Server: server, PlayerKnown: true}, listing.Run{Server: server}

	for _, step := range []struct {
		what         string
		run          listing.Run
		served, want []string
	}{
		{"in the group", known, []string{"a", "mine"}, []string{"a", "mine"}},
		{"not signed in", unknown, []string{"a", "b"}, []string{"a", "b", "mine"}},
		{"another server", listing.Run{Server: otherServer}, []string{"a"}, []string{"a"}},
		{"no longer in the group", known, []string{"a"}, []string{"a"}},
		{"not signed in afterwards", unknown, []string{"a"}, []string{"a"}},
	} {
		if got := listing.Exclusions(step.served, record, step.run); !slices.Equal(got, step.want) {
			t.Errorf("%s: got %v, want %v", step.what, got, step.want)
		}
	}
}

func TestTwoServersDoNotShareNotes(t *testing.T) {
	i := newInstall(t)
	i.sync(listed{preset: once("1", 1)})
	delete(i.disk, preset)

	i.server = otherServer
	i.expect("another server", i.sync(listed{preset: once("1", 1)}), outcome{added: []string{preset}})
}

func TestPathsCompareWithoutRegardToCase(t *testing.T) {
	i := newInstall(t)
	i.sync(listed{preset: once("1", 1)})
	i.disk[preset] = "mine"

	i.expect("other spelling", i.sync(listed{"BEPINEX/plugins/sain/HARD.json": once("2", 1)}), outcome{})
}

func TestAFormerAdminLosesTheMod(t *testing.T) {
	i := newInstall(t)

	i.expect("an admin", i.sync(listed{tool: group("t")}), outcome{added: []string{tool}})
	i.expect("still one", i.sync(listed{tool: group("t")}), outcome{})

	i.unknown = true
	i.expect("not known this time", i.sync(listed{}), outcome{})

	i.expect("no longer one", i.sync(listed{}), outcome{lost: []string{tool}})
	i.expect("afterwards", i.sync(listed{}), outcome{})
}

func TestAFirstTimeFileOfAGroupStaysWithThePlayer(t *testing.T) {
	i := newInstall(t)
	yes, round := true, 1
	i.sync(listed{tool: {Hash: "t", Group: &yes, Once: &round}})

	i.expect("no longer in the group", i.sync(listed{}), outcome{})
}

func TestAGroupFileThatEveryoneGetsNowIsNoLongerOne(t *testing.T) {
	i := newInstall(t)
	i.sync(listed{tool: group("t")})

	i.expect("for everyone", i.sync(listed{tool: always("t")}), outcome{})

	if left := i.record.GroupFiles(server); len(left) != 0 {
		t.Errorf("group files = %v, want none", left)
	}
}

func TestADamagedRecordChangesNothing(t *testing.T) {
	i := newInstall(t)
	i.disk[preset] = "mine"

	i.unreadable = true
	offer := listed{preset: once("2", 2), tool: once("t", 1)}
	i.expect("damaged", i.sync(offer), outcome{})
	i.expect("afterwards", i.sync(offer), outcome{})
}

func TestAFileTheServerCannotReadIsLeftAlone(t *testing.T) {
	i := newInstall(t)
	i.disk[preset] = "mine"

	i.expect("no hash", i.sync(listed{preset: once("", 5), tool: group("")}), outcome{})
}

func TestAPathThatIsGoneWithTheGroupTakesItsFilesAlong(t *testing.T) {
	record := installed.NewDelivered()
	record.SetGroupFiles(server, []string{"Admin/tool.exe", "AdminNotes/mine.txt"})

	run := listing.Run{Server: server, PlayerKnown: true, Exists: func(string) bool { return true }}
	lost := listing.Apply(fileset.NewByPath(), fileset.NewByPath(), record, run, true, nil, []string{"AdminNotes"})

	if !slices.Equal(lost, []string{"Admin/tool.exe"}) {
		t.Errorf("lost = %v, want only the file nobody switched off", lost)
	}
}
