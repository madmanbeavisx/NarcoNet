package main

import (
	"sync"
	"time"
)

// UploadProgressEvent is what the frontend listens on while an archive is being checked and sent.
const UploadProgressEvent = "narconet:upload-progress"

// UploadProgress is how far one archive has got.
//
// Tagged with its path because several are queued and their replies arrive in whatever order they
// finish, exactly as the upload replies do.
type UploadProgress struct {
	Path string `json:"path"`

	// Phase is checking or sending — the two steps that take long enough to watch.
	Phase string `json:"phase"`

	Done  int64 `json:"done"`
	Total int64 `json:"total"`
}

// progressRate is how often an event may be emitted for one archive.
//
// A body is read in tens of kilobytes at a time, so a modest upload would otherwise emit tens of
// thousands of events — each crossing into the webview to move a bar by a pixel. The last one is
// always sent whatever the rate, so a bar never stops short of where it finished.
const progressRate = 60 * time.Millisecond

// throttle limits how often progress for one archive is emitted.
type throttle struct {
	mutex sync.Mutex
	last  time.Time
}

// due reports whether enough time has passed, or this is the end of it.
func (t *throttle) due(done, total int64) bool {
	t.mutex.Lock()
	defer t.mutex.Unlock()

	now := time.Now()

	if done >= total || now.Sub(t.last) >= progressRate {
		t.last = now

		return true
	}

	return false
}

// progress emits one archive's progress, no faster than the rate allows.
func (s *NarcoNetService) progress(limit *throttle, path, phase string, done, total int64) {
	if s.app == nil || !limit.due(done, total) {
		return
	}

	s.app.Event.Emit(UploadProgressEvent, UploadProgress{
		Path:  path,
		Phase: phase,
		Done:  done,
		Total: total,
	})
}
