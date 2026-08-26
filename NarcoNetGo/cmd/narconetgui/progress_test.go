package main

import (
	"testing"
	"time"
)

func TestProgressIsThrottledButNeverStopsShort(t *testing.T) {
	// A body is read in tens of kilobytes at a time, so an unthrottled upload emits tens of thousands
	// of events. The last one must always get through, or a bar finishes at 97%.
	limit := &throttle{}

	var sent int

	for done := int64(1); done <= 1000; done++ {
		if limit.due(done, 1000) {
			sent++
		}
	}

	if sent >= 1000 {
		t.Errorf("emitted %d of 1000; the rate is not holding anything back", sent)
	}

	if sent < 1 {
		t.Error("emitted nothing at all")
	}

	// The final one is the one that matters: it is what leaves the bar full.
	if !limit.due(1000, 1000) {
		t.Error("the last update must always be emitted")
	}
}

func TestTimePassingLetsAnUpdateThrough(t *testing.T) {
	limit := &throttle{}

	if !limit.due(1, 1000) {
		t.Fatal("the first update should go")
	}

	if limit.due(2, 1000) {
		t.Error("a second update in the same instant should be held")
	}

	time.Sleep(progressRate + 10*time.Millisecond)

	if !limit.due(3, 1000) {
		t.Error("an update after the rate has passed should go")
	}
}
