import AppKit
import WebKit

final class SmokeDelegate: NSObject, NSApplicationDelegate, WKNavigationDelegate, WKScriptMessageHandler {
    private var window: ReadingPanel!
    private var webView: WKWebView!
    private var dragHandle: ReaderDragHandle!
    private var mouseLocation = NSPoint.zero
    private var didStart = false
    private var webCompleted = false
    private var hiddenDuringWork = false
    private var previousApp: NSRunningApplication?

    func applicationDidFinishLaunching(_ notification: Notification) {
        // Isolated, offscreen fixture: no website, account, cookies, or user preferences.
        window = ReadingPanel(contentRect: NSRect(x: -10000, y: -10000, width: 400, height: 400),
                         styleMask: [.borderless, .resizable, .nonactivatingPanel], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = .nonPersistent()
        configuration.userContentController.add(self, name: "busyStarted")
        guard let template = try? String(contentsOfFile: "Resources/appearance.js", encoding: .utf8) else {
            fail("Cannot load wheel routing script")
        }
        let script = template.replacingOccurrences(of: "__READER_SETTINGS__", with: "{transparent:true,opacity:0}")
        configuration.userContentController.addUserScript(WKUserScript(source: script, injectionTime: .atDocumentStart,
                                                                         forMainFrameOnly: true))
        webView = WKWebView(frame: window.contentView!.bounds, configuration: configuration)
        webView.navigationDelegate = self
        let content = NSView(frame: webView.frame)
        webView.autoresizingMask = [.width, .height]
        content.addSubview(webView)
        dragHandle = ReaderDragHandle(frame: NSRect(x: 168, y: 368, width: 64, height: 20)) { [unowned self] in
            self.mouseLocation
        }
        content.addSubview(dragHandle)
        window.contentView = content
        window.wheelContentView = webView
        window.isReadingPage = { true }
        window.orderFrontRegardless()
        webView.loadHTMLString("""
        <html><body><main class="readerChapterContent" style="height:300px;overflow-y:auto">
          <p style="height:420px">Isolated window lifecycle test</p>
          <section class="reader_float_review_with_range_panel_wrapper" style="position:absolute;left:20px;top:20px">
            <div class="reviews_panel" style="width:100px;height:80px;overflow-y:auto">
              <div style="height:400px">Comment list</div>
            </div>
          </section>
        </main></body></html>
        """, baseURL: URL(string: "https://weread.qq.com/web/reader/local-fixture"))
        DispatchQueue.main.asyncAfter(deadline: .now() + 15) { self.fail("Timed out") }
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard !didStart else { return }
        didStart = true
        window.makeKey()
        webView.evaluateJavaScript("window.pageKeys=[]; document.addEventListener('keydown', e => window.pageKeys.push(e.key))") { _, error in
            guard error == nil else { self.fail("Cannot install isolated key probe") }
            self.window.sendPageKey(next: true, timestamp: 1)
            self.window.sendPageKey(next: false, timestamp: 2)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) {
                webView.evaluateJavaScript("JSON.stringify(window.pageKeys)") { result, error in
                    guard error == nil, result as? String == "[\"ArrowRight\",\"ArrowLeft\"]" else {
                        self.fail("Native wheel page keys did not reach WebKit")
                    }
                    print("PASS: native wheel page keys reach WebKit once each")
                    self.testWheelRouting()
                }
            }
        }
    }

    private func testWheelRouting() {
        previousApp = NSWorkspace.shared.frontmostApplication
        NSApp.activate(ignoringOtherApps: true)
        window.makeKey()
        let deadline = Date().addingTimeInterval(2)
        while !NSApp.isActive && Date() < deadline { RunLoop.current.run(until: Date().addingTimeInterval(0.01)) }
        guard NSApp.isActive, window.isKeyWindow else {
            fail("Wheel fixture requires focus (active: \(NSApp.isActive), key: \(window.isKeyWindow))")
        }
        sendWheel(atX: 40, y: 40, lines: -8)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) {
            self.webView.evaluateJavaScript("document.querySelector('.reviews_panel').scrollTop > 0 && pageKeys.length === 2") { result, _ in
                guard result as? Bool == true else { self.fail("Comment wheel must scroll the list without a page key") }
                self.testCommentBoundary()
            }
        }
    }

    private func testCommentBoundary() {
        webView.evaluateJavaScript("""
            const list = document.querySelector('.reviews_panel');
            list.scrollTop = 10000;
            const topReviews = document.createElement('div');
            topReviews.className = 'reader_float_top_reviews_panel_wrapper';
            topReviews.innerHTML = '<div class="top_reviews_panel" style="position:absolute;left:150px;top:20px;width:50px;height:80px;overflow:hidden">Comments</div>';
            document.body.append(topReviews);
            !window.qingduCanPageWithWheel(170, 40);
            """) { result, error in
            guard error == nil, result as? Bool == true else { self.fail("Top reviews panel must not be a page turn target") }
            self.sendWheel(atX: 40, y: 40, lines: -8)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) {
                self.webView.evaluateJavaScript("pageKeys.length === 2") { result, _ in
                    guard result as? Bool == true else { self.fail("Comment wheel must not page at the list boundary") }
                    self.testBodyWheel()
                }
            }
        }
    }

    private func testBodyWheel() {
        sendWheel(atX: 220, y: 40, lines: -8)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) {
            self.webView.evaluateJavaScript("pageKeys.length === 3 && pageKeys.at(-1) === 'ArrowRight'") { result, _ in
                guard result as? Bool == true else { self.fail("Body wheel must send the native page key") }
                self.previousApp?.activate(options: [])
                print("PASS: comment wheel scrolls the list without paging at its boundary and body wheel turns the page")
                self.testWindowDrag()
            }
        }
    }

    private func sendWheel(atX x: CGFloat, y: CGFloat, lines: Int32) {
        guard let screen = NSScreen.screens.first,
              let raw = CGEvent(scrollWheelEvent2Source: nil, units: .line, wheelCount: 1,
                                wheel1: lines, wheel2: 0, wheel3: 0) else { fail("Cannot create a wheel event") }
        // An unattached CGEvent uses screen coordinates. Match the local coordinates used by sendEvent.
        raw.location = CGPoint(x: x, y: screen.frame.height - window.contentView!.bounds.height + y)
        guard let event = NSEvent(cgEvent: raw) else { fail("Cannot convert the wheel event") }
        window.sendEvent(event)
    }

    private func testWindowDrag() {
        let geometry = "JSON.stringify([innerWidth, innerHeight, window.pageKeys])"
        webView.evaluateJavaScript(geometry) { result, error in
            guard error == nil, let initialGeometry = result as? String else { self.fail("Cannot read initial viewport") }
            let frame = self.window.frame
            let start = self.dragHandle.convert(NSPoint(x: 32, y: 10), to: nil)
            let screenStart = self.window.convertPoint(toScreen: start)
            func event(_ type: NSEvent.EventType, at point: NSPoint) -> NSEvent {
                NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: 0,
                    windowNumber: self.window.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1)!
            }
            self.dragHandle.mouseDown(with: event(.leftMouseDown, at: start))
            for offset in [NSPoint(x: 16, y: -10), NSPoint(x: 31, y: -24)] {
                self.mouseLocation = NSPoint(x: screenStart.x + offset.x, y: screenStart.y + offset.y)
                self.dragHandle.mouseDragged(with: event(.leftMouseDragged, at: NSPoint(x: start.x + offset.x, y: start.y + offset.y)))
                guard self.window.frame == NSRect(origin: NSPoint(x: frame.minX + offset.x, y: frame.minY + offset.y),
                    size: frame.size) else { self.fail("Dragging the handle must move the window without resizing it") }
            }
            let moved = self.window.frame
            self.dragHandle.mouseUp(with: event(.leftMouseUp, at: start))
            self.mouseLocation.x += 10
            self.dragHandle.mouseDragged(with: event(.leftMouseDragged, at: NSPoint(x: start.x + 10, y: start.y)))
            guard self.window.frame == moved else { self.fail("Mouse up must end the drag") }
            self.webView.evaluateJavaScript(geometry) { result, error in
                guard error == nil, result as? String == initialGeometry else {
                    self.fail("Dragging changed the viewport or lost live page state")
                }
                print("PASS: dragging moves only the window origin and preserves the live WebKit viewport")
                self.testBusyHide()
            }
        }
    }

    private func testBusyHide() {
        // Keep the WebContent process busy for 2 seconds. The native hide must not wait.
        webView.evaluateJavaScript("window.webkit.messageHandlers.busyStarted.postMessage('started'); const start = performance.now(); while (performance.now() - start < 2000) {} ; true") { result, error in
            self.webCompleted = true
            guard error == nil, result as? Bool == true, self.hiddenDuringWork else {
                self.fail("Web work or concurrent hide did not complete as expected")
            }
            self.window.orderFrontRegardless()
            guard self.window.isVisible else { self.fail("Window did not restore") }
            WindowVisibility.hide(self.window)
            guard !self.window.isVisible else { self.fail("Restored window did not hide") }
            print("PASS: restore and repeated hide; no WebKit wait on native hide path")
            fflush(stdout)
            NSApp.terminate(nil)
        }
    }

    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.name == "busyStarted", message.body as? String == "started" else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) {
            guard !self.webCompleted, self.window.isVisible else { self.fail("Invalid busy-page fixture") }
            let start = DispatchTime.now().uptimeNanoseconds
            WindowVisibility.hide(self.window)
            let milliseconds = Double(DispatchTime.now().uptimeNanoseconds - start) / 1_000_000
            guard !self.window.isVisible else { self.fail("Window remained visible") }
            guard milliseconds < 500 else { self.fail("Native hide exceeded 500 ms while page was busy") }
            self.hiddenDuringWork = true
            print(String(format: "PASS: native hide while JavaScript busy: %.2f ms", milliseconds))
        }
    }

    private func fail(_ message: String) -> Never {
        fputs("FAIL: \(message)\n", stderr)
        exit(1)
    }
}

@main
struct WindowSmokeTests {
    static func main() {
        let application = NSApplication.shared
        let delegate = SmokeDelegate()
        application.delegate = delegate
        application.setActivationPolicy(.accessory)
        application.run()
        withExtendedLifetime(delegate) {}
    }
}
