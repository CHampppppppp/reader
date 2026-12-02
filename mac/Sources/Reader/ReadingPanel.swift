import AppKit
import WebKit

struct WheelPagingState {
    private var accumulated = 0.0
    private var lastEvent = -Double.infinity
    private var lastTurn = -Double.infinity

    mutating func reset() { self = WheelPagingState() }
    mutating func clearMotion() { accumulated = 0; lastEvent = -Double.infinity }

    // Returns +1 for next page, -1 for previous. No timers or queued page turns.
    mutating func consume(delta: Double, precise: Bool, momentum: Bool, time: Double, eligible: Bool) -> Int? {
        guard eligible, delta.isFinite, time.isFinite else { reset(); return nil }
        guard !momentum, delta != 0 else { return nil }
        if time - lastEvent > 0.35 || accumulated * delta < 0 { accumulated = 0 }
        lastEvent = time
        guard time - lastTurn >= 0.3 else { accumulated = 0; return nil }
        accumulated += delta
        guard abs(accumulated) >= (precise ? 40 : 1) else { return nil }
        let direction = accumulated < 0 ? 1 : -1
        accumulated = 0
        lastTurn = time
        return direction
    }
}

final class ReaderCloseButton: NSButton {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

final class ReaderDragHandle: NSView {
    private let mouseLocation: () -> NSPoint
    private var dragOffset: NSPoint?

    init(frame: NSRect = .zero, mouseLocation: @escaping () -> NSPoint = { NSEvent.mouseLocation }) {
        self.mouseLocation = mouseLocation
        super.init(frame: frame)
    }

    required init?(coder: NSCoder) {
        mouseLocation = { NSEvent.mouseLocation }
        super.init(coder: coder)
    }

    override var mouseDownCanMoveWindow: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .openHand)
    }

    override func mouseDown(with event: NSEvent) {
        dragOffset = nil
        guard let window, window.attachedSheet == nil, NSApp.modalWindow == nil else { return }
        let mouse = window.convertPoint(toScreen: event.locationInWindow)
        dragOffset = NSPoint(x: mouse.x - window.frame.minX, y: mouse.y - window.frame.minY)
    }

    override func mouseDragged(with event: NSEvent) {
        guard let window, let dragOffset else { return }
        // Queued events can refer to the window's previous origin.
        let mouse = mouseLocation()
        window.setFrameOrigin(NSPoint(x: mouse.x - dragOffset.x, y: mouse.y - dragOffset.y))
    }

    override func mouseUp(with event: NSEvent) {
        dragOffset = nil
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor(white: 0.1, alpha: 0.02).setFill()
        NSBezierPath(rect: bounds).fill()
        let marker = NSBezierPath(roundedRect: NSRect(x: bounds.midX - 16, y: bounds.midY - 2, width: 32, height: 4),
                                  xRadius: 2, yRadius: 2)
        NSColor(white: 0.5, alpha: 0.85).setFill()
        marker.fill()
    }
}

final class ReadingPanel: NSPanel {
    var onHide: (() -> Void)?
    var onReturnToBooks: (() -> Void)?
    var isReadingPage: (() -> Bool)?
    weak var wheelContentView: NSView?
    private var wheelState = WheelPagingState()
    private var wheelLookups = 0
    private var wheelGeneration = 0
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if handleReadingKey(event) { return true }
        return super.performKeyEquivalent(with: event)
    }

    private func handleReadingKey(_ event: NSEvent) -> Bool {
        guard event.type == .keyDown, NSApp.isActive, isKeyWindow,
              attachedSheet == nil, NSApp.modalWindow == nil else { return false }
        let modifiers = event.modifierFlags.intersection([.command, .control, .option, .shift])
        // Match the app's Option shortcuts before WebKit interprets the input as text.
        if modifiers == .option { return NSApp.mainMenu?.performKeyEquivalent(with: event) == true }
        guard modifiers.isEmpty else { return false }
        let action: (() -> Void)?
        switch event.keyCode {
        case 126: action = onHide
        case 125: action = onReturnToBooks
        default: return false
        }
        guard let action else { return false }
        if !event.isARepeat { action() }
        return true
    }

    override func sendEvent(_ event: NSEvent) {
        if ignoresMouseEvents && event.type == .scrollWheel { return }
        if handleWheel(event) { return }
        // Some non-Command keys take the ordinary key-event path.
        if handleReadingKey(event) { return }
        super.sendEvent(event)
    }

    func setMousePassthrough(_ enabled: Bool) {
        // Explicitly set false in interactive mode so the clear window takes mouse events.
        ignoresMouseEvents = enabled
        resetWheelPaging()
    }

    func resetWheelPaging() {
        wheelState.reset()
        wheelGeneration += 1
    }

    private func clearWheelMotion() {
        wheelState.clearMotion()
        wheelGeneration += 1
    }

    private var canPageWithWheel: Bool {
        NSApp.isActive && isKeyWindow && isVisible && !ignoresMouseEvents &&
            attachedSheet == nil && NSApp.modalWindow == nil && isReadingPage?() == true
    }

    override func resignKey() {
        resetWheelPaging()
        super.resignKey()
    }

    private func handleWheel(_ event: NSEvent) -> Bool {
        guard event.type == .scrollWheel else { return false }
        guard isReadingPage?() == true, let view = wheelContentView,
              let hit = contentView?.hitTest(event.locationInWindow), hit === view || hit.isDescendant(of: view) else {
            resetWheelPaging()
            return false
        }
        guard event.modifierFlags.intersection([.command, .control, .option, .shift]).isEmpty,
              abs(event.scrollingDeltaY) > abs(event.scrollingDeltaX) else {
            clearWheelMotion()
            return false
        }
        // Block background-window scrolling before letting the live page receive the wheel.
        guard canPageWithWheel else { resetWheelPaging(); return true }
        guard event.momentumPhase.isEmpty, let browser = view as? WKWebView else { return false }
        // Bound outstanding hit tests if the web process is too busy to keep up with input.
        guard wheelLookups < 16 else { clearWheelMotion(); return false }

        let point = browser.convert(event.locationInWindow, from: nil)
        let x = (point.x - browser.bounds.minX) / browser.pageZoom
        let y = (browser.isFlipped ? point.y - browser.bounds.minY : browser.bounds.maxY - point.y) / browser.pageZoom
        let timestamp = event.timestamp
        let received = ProcessInfo.processInfo.systemUptime
        let delta = Double(event.scrollingDeltaY)
        let precise = event.hasPreciseScrollingDeltas
        let generation = wheelGeneration
        wheelLookups += 1
        browser.evaluateJavaScript("window.qingduCanPageWithWheel?.(\(x), \(y)) === true") { [weak self] result, _ in
            guard let self else { return }
            self.wheelLookups -= 1
            guard self.wheelGeneration == generation, self.canPageWithWheel else { return }
            guard result as? Bool == true, ProcessInfo.processInfo.systemUptime - received < 0.3 else {
                self.wheelState.clearMotion()
                return
            }
            if let direction = self.wheelState.consume(delta: delta, precise: precise, momentum: false,
                                                       time: timestamp, eligible: true) {
                self.sendPageKey(next: direction > 0, timestamp: timestamp)
            }
        }
        return false
    }

    func sendPageKey(next: Bool, timestamp: TimeInterval) {
        guard let view = wheelContentView, makeFirstResponder(view) else { return }
        let characters = next ? "\u{f703}" : "\u{f702}"
        for type in [NSEvent.EventType.keyDown, .keyUp] {
            guard let key = NSEvent.keyEvent(with: type, location: .zero, modifierFlags: [.function, .numericPad],
                timestamp: timestamp, windowNumber: windowNumber, context: nil, characters: characters,
                charactersIgnoringModifiers: characters, isARepeat: false, keyCode: next ? 124 : 123) else { continue }
            sendEvent(key)
        }
    }
}

final class TransparentWebView: WKWebView {
    override var isOpaque: Bool { false }
    private(set) var backgroundTransparencyAvailable = false

    override init(frame: NSRect, configuration: WKWebViewConfiguration) {
        super.init(frame: frame, configuration: configuration)
        configureTransparentBackground()
    }

    required init?(coder: NSCoder) {
        super.init(coder: coder)
        configureTransparentBackground()
    }

    private func configureTransparentBackground() {
        underPageBackgroundColor = .clear
        // underPageBackgroundColor only controls the underlay; macOS WebKit also paints
        // a native page background. This SPI has no equivalent public macOS API.
        // https://bugs.webkit.org/show_bug.cgi?id=221663
        if responds(to: NSSelectorFromString("_setDrawsBackground:")) ||
            responds(to: NSSelectorFromString("setDrawsBackground:")) {
            setValue(false, forKey: "drawsBackground")
            backgroundTransparencyAvailable = true
        }
    }
}
