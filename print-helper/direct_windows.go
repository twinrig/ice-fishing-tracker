//go:build windows

package main

import (
	"fmt"
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
)

// sendRawWindowsQueue writes a raw Brother raster job to a Windows printer
// queue with datatype RAW so the Brother driver passes the bytes through
// untouched (no need to replace the USB driver with WinUSB/libusb).
func sendRawWindowsQueue(printerName string, job []byte) error {
	if strings.TrimSpace(printerName) == "" {
		return fmt.Errorf("direct mode via the Windows queue needs printer = the exact queue name")
	}
	return writeRawSpooler(printerName, job)
}

type docInfo1 struct {
	pDocName    *uint16
	pOutputFile *uint16
	pDatatype   *uint16
}

func writeRawSpooler(printerName string, job []byte) error {
	if len(job) == 0 {
		return fmt.Errorf("empty print job")
	}
	winspool := windows.NewLazySystemDLL("winspool.drv")
	openPrinter := winspool.NewProc("OpenPrinterW")
	closePrinter := winspool.NewProc("ClosePrinter")
	startDoc := winspool.NewProc("StartDocPrinterW")
	endDoc := winspool.NewProc("EndDocPrinter")
	startPage := winspool.NewProc("StartPagePrinter")
	endPage := winspool.NewProc("EndPagePrinter")
	writePrinter := winspool.NewProc("WritePrinter")

	name, err := windows.UTF16PtrFromString(printerName)
	if err != nil {
		return err
	}
	var h windows.Handle
	r, _, e := openPrinter.Call(uintptr(unsafe.Pointer(name)), uintptr(unsafe.Pointer(&h)), 0)
	if r == 0 {
		return fmt.Errorf("OpenPrinter %q: %v", printerName, e)
	}
	defer closePrinter.Call(uintptr(h))

	docName, _ := windows.UTF16PtrFromString("Ice Fish Fest ticket")
	datatype, _ := windows.UTF16PtrFromString("RAW")
	di := docInfo1{pDocName: docName, pDatatype: datatype}
	jobID, _, e := startDoc.Call(uintptr(h), 1, uintptr(unsafe.Pointer(&di)))
	if jobID == 0 {
		return fmt.Errorf("StartDocPrinter RAW: %v", e)
	}
	ok := false
	defer func() {
		if !ok {
			endDoc.Call(uintptr(h))
		}
	}()

	if r, _, e = startPage.Call(uintptr(h)); r == 0 {
		return fmt.Errorf("StartPagePrinter: %v", e)
	}
	var written uint32
	r, _, e = writePrinter.Call(uintptr(h), uintptr(unsafe.Pointer(&job[0])), uintptr(len(job)), uintptr(unsafe.Pointer(&written)))
	if r == 0 {
		endPage.Call(uintptr(h))
		return fmt.Errorf("WritePrinter: %v", e)
	}
	if int(written) != len(job) {
		endPage.Call(uintptr(h))
		return fmt.Errorf("WritePrinter short write: %d of %d", written, len(job))
	}
	if r, _, e = endPage.Call(uintptr(h)); r == 0 {
		return fmt.Errorf("EndPagePrinter: %v", e)
	}
	if r, _, e = endDoc.Call(uintptr(h)); r == 0 {
		return fmt.Errorf("EndDocPrinter: %v", e)
	}
	ok = true
	return nil
}
