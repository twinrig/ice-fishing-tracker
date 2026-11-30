//go:build windows

package main

import (
	"path/filepath"
	"strings"

	"golang.org/x/sys/windows/registry"
)

// registrySumatraCandidates returns exe paths from App Paths and uninstall keys.
func registrySumatraCandidates() []string {
	var out []string
	seen := map[string]bool{}
	add := func(p string) {
		p = strings.TrimSpace(strings.Trim(p, `"`))
		if p == "" {
			return
		}
		// DisplayIcon often has a ",0" suffix.
		if i := strings.Index(p, ","); i > 0 && strings.HasSuffix(strings.ToLower(p[:i]), ".exe") {
			p = p[:i]
		}
		key := strings.ToLower(p)
		if seen[key] {
			return
		}
		seen[key] = true
		out = append(out, p)
	}
	addExeOrDir := func(p string) {
		p = strings.TrimSpace(strings.Trim(p, `"`))
		if p == "" {
			return
		}
		if strings.HasSuffix(strings.ToLower(strings.TrimSuffix(p, `\`)), ".exe") || strings.HasSuffix(strings.ToLower(p), ".exe") {
			add(p)
			return
		}
		add(filepath.Join(p, "SumatraPDF.exe"))
	}

	appPaths := []struct {
		root registry.Key
		path string
	}{
		{registry.CURRENT_USER, `Software\Microsoft\Windows\CurrentVersion\App Paths\SumatraPDF.exe`},
		{registry.LOCAL_MACHINE, `Software\Microsoft\Windows\CurrentVersion\App Paths\SumatraPDF.exe`},
		{registry.LOCAL_MACHINE, `Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\SumatraPDF.exe`},
		{registry.CURRENT_USER, `Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\SumatraPDF.exe`},
	}
	for _, k := range appPaths {
		h, err := registry.OpenKey(k.root, k.path, registry.QUERY_VALUE)
		if err != nil {
			continue
		}
		if def, _, err := h.GetStringValue(""); err == nil {
			addExeOrDir(def)
		}
		if dir, _, err := h.GetStringValue("Path"); err == nil {
			addExeOrDir(dir)
		}
		h.Close()
	}

	uninstall := []struct {
		root registry.Key
		path string
	}{
		{registry.CURRENT_USER, `Software\Microsoft\Windows\CurrentVersion\Uninstall`},
		{registry.LOCAL_MACHINE, `Software\Microsoft\Windows\CurrentVersion\Uninstall`},
		{registry.LOCAL_MACHINE, `Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall`},
		{registry.CURRENT_USER, `Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall`},
	}
	for _, u := range uninstall {
		root, err := registry.OpenKey(u.root, u.path, registry.ENUMERATE_SUB_KEYS)
		if err != nil {
			continue
		}
		names, err := root.ReadSubKeyNames(-1)
		if err != nil {
			root.Close()
			continue
		}
		for _, name := range names {
			sub, err := registry.OpenKey(root, name, registry.QUERY_VALUE)
			if err != nil {
				continue
			}
			display, _, _ := sub.GetStringValue("DisplayName")
			if !strings.Contains(strings.ToLower(name), "sumatra") && !strings.Contains(strings.ToLower(display), "sumatra") {
				sub.Close()
				continue
			}
			if loc, _, err := sub.GetStringValue("InstallLocation"); err == nil {
				addExeOrDir(loc)
			}
			if icon, _, err := sub.GetStringValue("DisplayIcon"); err == nil {
				addExeOrDir(icon)
			}
			sub.Close()
		}
		root.Close()
	}
	return out
}
