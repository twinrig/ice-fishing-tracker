//go:build !windows

package main

import "fmt"

func sendRawWindowsQueue(printerName string, job []byte) error {
	return fmt.Errorf("direct_target = usb uses the Windows printer queue (RAW); this computer is not Windows. Use direct_target = tcp://IP:9100 for a network QL such as the QL-1060N")
}
