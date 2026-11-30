package main

import (
	"bytes"
	"fmt"
	"net"
	"net/url"
	"strings"
	"time"
)

// parseDirectTarget returns "usb" (Windows printer queue, RAW) or a host:port for TCP 9100.
func parseDirectTarget(s string) (kind, addr string, err error) {
	v := strings.TrimSpace(s)
	if v == "" || strings.EqualFold(v, "usb") || strings.EqualFold(v, "queue") || strings.EqualFold(v, "spooler") {
		return "usb", "", nil
	}
	if strings.Contains(v, "://") {
		u, err := url.Parse(v)
		if err != nil {
			return "", "", fmt.Errorf("direct_target: %w", err)
		}
		if !strings.EqualFold(u.Scheme, "tcp") && !strings.EqualFold(u.Scheme, "raw") && !strings.EqualFold(u.Scheme, "socket") {
			return "", "", fmt.Errorf("direct_target: unsupported scheme %q (use usb or tcp://IP:9100)", u.Scheme)
		}
		host := u.Host
		if host == "" {
			host = u.Path
		}
		if !strings.Contains(host, ":") {
			host += ":9100"
		}
		return "tcp", host, nil
	}
	// Bare "192.168.1.8" or "192.168.1.8:9100"
	host := v
	if !strings.Contains(host, ":") {
		host += ":9100"
	}
	return "tcp", host, nil
}

func (h *handler) resolveDirectModel() (qlModel, error) {
	if h.cfg.DirectModel != "" {
		return resolveQLModel(h.cfg.DirectModel)
	}
	return resolveQLModel(h.cfg.Printer)
}

func (h *handler) sendDirect(job []byte) error {
	kind, addr, err := parseDirectTarget(h.cfg.DirectTarget)
	if err != nil {
		return err
	}
	if kind == "tcp" {
		return sendRawTCP(addr, job)
	}
	return sendRawWindowsQueue(h.cfg.Printer, job)
}

func sendRawTCP(addr string, job []byte) error {
	c, err := net.DialTimeout("tcp", addr, 5*time.Second)
	if err != nil {
		return fmt.Errorf("direct TCP %s: %w", addr, err)
	}
	defer c.Close()
	_ = c.SetDeadline(time.Now().Add(30 * time.Second))
	n, err := c.Write(job)
	if err != nil {
		return fmt.Errorf("direct TCP write: %w", err)
	}
	if n != len(job) {
		return fmt.Errorf("direct TCP short write: %d of %d", n, len(job))
	}
	return nil
}

func probeDirectTCP(addr string) bool {
	c, err := net.DialTimeout("tcp", addr, 400*time.Millisecond)
	if err != nil {
		return false
	}
	_ = c.Close()
	return true
}

func pngMagic(b []byte) bool {
	return bytes.HasPrefix(b, []byte{0x89, 0x50, 0x4E, 0x47})
}

func rasterFromPNG(model qlModel, png []byte) ([]byte, error) {
	rows, err := decodeTicketImage(bytes.NewReader(png))
	if err != nil {
		return nil, err
	}
	return buildQLJob(model, rows)
}
