package main

import (
	"net/url"
	"testing"
)

func TestReleaseRequiresHTTPS(t *testing.T) {
	feed, err := url.Parse(publicFeed)
	if err != nil || !httpsURL(feed) {
		t.Fatal("invalid default update URL")
	}
	feed.Scheme = "http"
	if httpsURL(feed) {
		t.Fatal("accepted cleartext update URL")
	}
}

func TestNextVersion(t *testing.T) {
	for _, test := range []struct {
		name      string
		floor     int
		version   string
		published *manifest
		wantCode  int
		wantName  string
	}{
		{"first release", 10, "0.10.0", nil, 11, "0.10.1"},
		{"increment OSS release", 10, "0.10.0", &manifest{VersionCode: 12, VersionName: "0.10.2"}, 13, "0.10.3"},
		{"configured floor is newer", 15, "1.0.0", &manifest{VersionCode: 12, VersionName: "0.10.2"}, 16, "1.0.1"},
	} {
		t.Run(test.name, func(t *testing.T) {
			code, name, err := nextVersion(test.floor, test.version, test.published)
			if err != nil || code != test.wantCode || name != test.wantName {
				t.Fatalf("nextVersion = (%d, %q, %v), want (%d, %q, nil)", code, name, err, test.wantCode, test.wantName)
			}
		})
	}
}

func TestNextVersionRejectsOverflow(t *testing.T) {
	if _, _, err := nextVersion(maxCode, "0.1.0", nil); err == nil {
		t.Fatal("expected versionCode overflow to fail")
	}
	if _, _, err := nextVersion(10, "0.1.999999999", nil); err == nil {
		t.Fatal("expected patch component overflow to fail")
	}
}
