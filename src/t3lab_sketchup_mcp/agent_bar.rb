require 'json'

module T3Lab
  module SketchUpMCP
    # The Agent Cursors bar: an HtmlDialog (ui/agent_bar.html) that gets the whole state with render(view).
    # A 1 s timer keeps "12 s ago" and the running seconds fresh while the dialog is open.
    class AgentBar
      PREF_KEY = 'T3LabAgentCursors'.freeze

      def initialize
        @dialog = UI::HtmlDialog.new(
          dialog_title: T3Style::TITLE, preferences_key: PREF_KEY, scrollable: false, resizable: true,
          width: 340, height: 640, min_width: 280, min_height: 360, style: UI::HtmlDialog::STYLE_UTILITY
        )
        @dialog.set_file(File.join(__dir__, 'ui', 'agent_bar.html'))
        @dialog.add_action_callback('action') { |_ctx, name, value| on_action(name.to_s, value.to_s) }
        @dialog.set_on_closed { stop_timer }
        @ready = false
        @pending = nil
      end

      def visible?
        @dialog.visible?
      end

      def show
        @dialog.show unless @dialog.visible?
        start_timer
      end

      def close
        stop_timer
        @dialog.close if @dialog.visible?
      end

      def update(view)
        @dark_shown = view['dark']
        json = JSON.generate(view)
        if @ready
          @dialog.execute_script("render(#{json})")
        else
          @pending = json
        end
      end

      private

      def start_timer
        return if @timer

        @timer = UI.start_timer(1.0, true) do
          next unless @dialog.visible?

          view = AgentCursors.snapshot
          # new steps, or a theme picked in MCP Connection: the bar redraws
          update(view) if AgentCursors.feed.any? || view['agents'].any? || view['dark'] != @dark_shown
        end
      end

      def stop_timer
        UI.stop_timer(@timer) if @timer
        @timer = nil
      end

      def on_action(name, value)
        case name
        when 'ready'
          @ready = true
          update(AgentCursors.snapshot)
        when 'show_on_model' then AgentCursors.set_option('show_on_model', value == 'true')
        when 'follow' then AgentCursors.set_option('follow', value == 'true')
        when 'pause' then AgentCursors.set_paused(value == 'true')
        when 'select' then AgentCursors.select_touched
        when 'replay' then AgentCursors.replay
        when 'clear' then AgentCursors.clear
        end
      rescue StandardError => e
        Log.error("agent bar #{name}: #{e.message}")
      end
    end

    # "Show on model" (docs/agent-cursors-ui.md §8), SketchUp 2023+ (Sketchup::Overlay); older versions keep the bar only.
    # Per AI app a solid dart in its role colour and one label pill inverse to the model's background, drawn in screen
    # space (draw2d), that glides to what a call touched and draws along the edges it created; a 3D box round each thing
    # (green created, blue changed) whose line thickens once, with its label pill; the boxes of the last steps stay thin
    # until Clear. Sizes are screen px × UI.scale_factor, so a cursor keeps its size at any zoom; zoomed out, labels shorten
    # and agents close together group (T3Style.layout, the same rules as Revit and AutoCAD). Animation is a UI timer at
    # MAX_FPS that runs only while something moves; a 0.5 s timer turns result → thinking → idle (faded) → gone and stops
    # when no cursor is left. Deleted entities have no bounds left in SketchUp, so a delete shows no frame.
    if defined?(Sketchup::Overlay)
      class AgentOverlay < Sketchup::Overlay
        MAX_STEPS = 8
        MAX_BOXES = 12
        BOX_LABELS = 4
        MAX_PATH = 8
        EDGES = [[0, 1], [1, 3], [3, 2], [2, 0], [4, 5], [5, 7], [7, 6], [6, 4], [0, 4], [1, 5], [2, 6], [3, 7]].freeze

        Cursor = Struct.new(:name, :color, :slot, :legs, :at, :state, :text, :since, :seen, :size, :pulse_at)

        def initialize
          super('t3lab.agent_cursors', 'T3Lab Agent Cursors', description: 'What AI apps do in the model through T3Lab MCP')
          @recent = []    # [bounding box, action] of the last steps: thin, until Clear
          @boxes = []     # the last step's boxes: { bb:, action:, label:, start:, until: }
          @pulses = []    # { at: Point3d, start: }
          @cursors = {}
          @next_slot = 0
        end

        # ---------------------------------------------------------------- fed by AgentCursors

        # Settings changed or Clear: the thin boxes of the last changed steps again (or nothing when turned off).
        def update
          @recent = []
          if on?
            model = Sketchup.active_model
            AgentCursors.feed.select { |s| s.state == :ok && s.changed > 0 }.first(MAX_STEPS).each do |s|
              bb = bounds((s.created + s.modified).map { |id| Tools.find(model, id) }.compact)
              @recent << [bb, s.created.any? ? 'create' : 'modify'] if bb
            end
          else
            clear
          end
          invalidate
        rescue StandardError => e
          Log.error("overlay: #{e.message}")
        end

        def clear
          @boxes.clear
          @pulses.clear
          @cursors.clear
          stop_timers
        end

        # A call ended: the agent's cursor glides to what it created or changed (drawing along new edges), frames it, says it.
        def step_done(step, name, color)
          return unless on?

          model = Sketchup.active_model
          made = step.created.map { |id| Tools.find(model, id) }.compact
          changed = step.modified.map { |id| Tools.find(model, id) }.compact
          ents = (made + changed).first(MAX_BOXES)
          c = @cursors[name]
          if ents.empty?
            set_state(name, step.state == :ok ? :done : :failed, step.error || step.caption) if c
            return
          end
          now = Time.now
          travel = 0.0
          c ||= (@cursors[name] = Cursor.new(name, color, (@next_slot += 1) - 1, [], center(ents.first), :idle, '', now, now, -1, nil))
          c.color = color
          path = made.select { |e| e.is_a?(Sketchup::Edge) }.first(MAX_PATH).map { |e| [e.start.position, e.end.position] }
          c.legs = []
          start = c.at
          if path.any?
            path.each_with_index do |(a, b), i|
              hop = i.zero? ? T3Style::GLIDE_MS : T3Style::HOP_MS
              c.legs << { from: start, to: a, start: now + travel / 1000.0, ms: hop, draw: false }
              travel += hop
              ms = [[pixels(a, b) / DRAW_PX_PER_MS, 60].max, 900].min
              c.legs << { from: a, to: b, start: now + travel / 1000.0, ms: ms, draw: true }
              travel += ms
              start = b
            end
          else
            target = center(ents.first)
            ms = [[220 + pixels(start, target) * 0.8, 220].max, T3Style::GLIDE_MS].min
            c.legs << { from: start, to: target, start: now, ms: ms, draw: false } if start.distance(target) > 0
            travel += ms
          end
          c.at = c.legs.empty? ? c.at : c.legs.last[:to]
          c.pulse_at = now + travel / 1000.0
          c.size = ents.first.respond_to?(:bounds) ? ents.first.bounds : nil
          set(c, :done, subject(made, changed) || step.caption)
          hold = T3Style::BOX_HOLD_S + travel / 1000.0
          @boxes = ents.each_with_index.map do |e, i|
            bb = bounds([e])
            next unless bb

            action = made.include?(e) ? 'create' : 'modify'
            { bb: bb, action: action, label: i < BOX_LABELS, subject: describe(e),
              start: now + T3Style::GLIDE_MS * 0.6 / 1000.0, until: now + hold }
          end.compact
          update
          start_timers
        end

        # A live state for a cursor already on the model (working, waiting, paused, failed, done).
        def set_state(name, state, text)
          c = @cursors[name]
          return unless c && on?
          return if c.state == state && c.text == text.to_s

          @pulses << { at: c.at, start: Time.now, color: c.color } if state == :working && c.state != :working
          set(c, state, text)
          start_timers
          invalidate
        end

        # ---------------------------------------------------------------- drawing

        def draw(view)
          return unless on?

          now = Time.now
          k = scale
          dark = dark_canvas?
          @recent.each { |bb, action| box(view, bb, ink(T3Style::ACTIONS[action], dark), 1) }
          labels = 0
          @boxes.each do |b|
            t = (now - b[:start]) / (T3Style::HIGHLIGHT_MS / 1000.0)
            width = T3Style::BOX_STROKE * (t.between?(0, 1) ? 1 + 2 * Math.sin(Math::PI * t) : 1)
            box(view, b[:bb], ink(T3Style::ACTIONS[b[:action]], dark), width * k)
            next unless b[:label] && labels < BOX_LABELS

            corners = (0..7).map { |i| view.screen_coords(b[:bb].corner(i)) }
            l = corners.map(&:x).min
            t2 = corners.map(&:y).min
            size = [corners.map(&:x).max - l, corners.map(&:y).max - t2].max
            next if size < T3Style::NAME_LABEL_MIN_PX * k

            labels += 1
            pill(view, l, t2 - (T3Style::LABEL_H + 3) * k, T3Style.box_caption(b[:action], b[:subject]), nil,
                 [ink(T3Style::ACTIONS[b[:action]], dark)], dark, 1.0)
          end
          trails(view, now, dark)
          @pulses.each do |pu|
            t = (now - pu[:start]) / (T3Style::PULSE_MS / 1000.0)
            next unless t.between?(0, 1)

            r = (T3Style::PULSE_FROM_PX + (T3Style::PULSE_TO_PX - T3Style::PULSE_FROM_PX) * (1 - (1 - t)**3)) * k
            ring(view, view.screen_coords(pu[:at]), r, color(ink(pu[:color], dark), 0.9 * (1 - t)), 1.5 * k)
          end
          cursors(view, now, dark, k)
        rescue StandardError => e
          Log.error("overlay draw: #{e.message}")
        end

        private

        DRAW_PX_PER_MS = 0.9

        def on?
          AgentCursors.enabled && AgentCursors.show_on_model
        end

        def invalidate
          Sketchup.active_model.active_view.invalidate
        end

        def scale
          UI.respond_to?(:scale_factor) ? UI.scale_factor : 1.0
        end

        def dark_canvas?
          c = Sketchup.active_model.rendering_options['BackgroundColor']
          (0.2126 * c.red + 0.7152 * c.green + 0.0722 * c.blue) < 128
        rescue StandardError
          false
        end

        def ink(hex, dark)
          T3Style.on_canvas(hex, dark)
        end

        def color(hex, alpha = 1.0)
          c = Sketchup::Color.new(hex)
          c.alpha = (alpha * 255).round.clamp(0, 255)
          c
        end

        def bounds(ents)
          bb = Geom::BoundingBox.new
          ents.each { |e| bb.add(e.bounds) if e.respond_to?(:bounds) }
          bb.empty? ? nil : bb
        end

        def center(e)
          e.respond_to?(:bounds) ? e.bounds.center : ORIGIN
        end

        def pixels(a, b)
          view = Sketchup.active_model.active_view
          view.screen_coords(a).distance(view.screen_coords(b)) / scale
        end

        def describe(e)
          name = e.respond_to?(:name) && !e.name.to_s.empty? ? e.name.to_s : nil
          kind = e.respond_to?(:typename) ? e.typename : e.class.name.split('::').last
          if e.is_a?(Sketchup::Edge)
            "Edge #{e.length.to_l}"
          elsif e.respond_to?(:definition)
            "#{kind} #{name || e.definition.name}"
          else
            name ? "#{kind} #{name}" : kind
          end
        rescue StandardError
          'Entity'
        end

        def subject(made, changed)
          ents = made.any? ? made : changed
          return nil if ents.empty?
          return describe(ents.first) if ents.length == 1

          kinds = ents.map { |e| e.respond_to?(:typename) ? e.typename : 'Entity' }.uniq
          kinds.length == 1 ? "#{kinds.first} ×#{ents.length}" : nil
        end

        def set(c, state, text)
          c.state = state
          c.text = text.to_s
          c.since = c.seen = Time.now
        end

        def box(view, bb, hex, width)
          pts = (0..7).map { |i| bb.corner(i) }
          view.line_width = width
          view.line_stipple = ''
          view.drawing_color = color(hex)
          view.draw(GL_LINES, EDGES.flat_map { |a, b| [pts[a], pts[b]] })
        end

        # The lines a cursor draws along new edges, growing behind its tip.
        def trails(view, now, dark)
          @cursors.each_value do |c|
            c.legs.each do |leg|
              next unless leg[:draw] && now >= leg[:start]

              t = [(now - leg[:start]) * 1000.0 / leg[:ms], 1.0].min
              to = Geom.linear_combination(1 - t, leg[:from], t, leg[:to])
              view.line_width = 2 * scale
              view.drawing_color = color(ink(c.color, dark))
              view.draw(GL_LINES, [leg[:from], to])
            end
          end
        end

        def ring(view, at, r, col, width)
          pts = (0..32).map { |i| a = 2 * Math::PI * i / 32; Geom::Point3d.new(at.x + r * Math.cos(a), at.y + r * Math.sin(a), 0) }
          view.line_width = width
          view.drawing_color = col
          view.draw2d(GL_LINE_STRIP, pts)
        end

        def rounded(x, y, w, h, r)
          r = [r, h / 2.0, w / 2.0].min
          pts = []
          [[x + w - r, y + r, -90], [x + w - r, y + h - r, 0], [x + r, y + h - r, 90], [x + r, y + r, 180]].each do |cx, cy, a0|
            (0..6).each do |i|
              a = (a0 + 15 * i) * Math::PI / 180
              pts << Geom::Point3d.new(cx + r * Math.cos(a), cy + r * Math.sin(a), 0)
            end
          end
          pts
        end

        def text_opts(k, bold, hex)
          { font: 'Segoe UI', size: (T3Style::LABEL_FONT * 0.75 * k).round, bold: bold, color: color(hex) }
        end

        def text_width(view, text, k, bold)
          return text.length * 6.2 * k unless view.respond_to?(:text_bounds)

          view.text_bounds(ORIGIN, text, text_opts(k, bold, '#000000')).width
        rescue StandardError
          text.length * 6.2 * k
        end

        # A label pill at (x, y) screen px: name (semibold), then a dot per colour in dots and the caption.
        def pill(view, x, y, name, caption, dots, dark, alpha)
          k = scale
          bg, fg, cap = T3Style.pill(dark)
          w = pill_width(view, name, caption, dots.length, k)
          h = T3Style::LABEL_H * k
          view.drawing_color = color(bg, alpha)
          view.draw2d(GL_POLYGON, rounded(x, y, w, h, h / 2.0))
          tx = x + T3Style::LABEL_PAD_X * k
          ty = y + (h - T3Style::LABEL_FONT * k * 1.05) / 2
          unless name.to_s.empty?
            view.draw_text(Geom::Point3d.new(tx, ty, 0), name, text_opts(k, true, fg))
            tx += text_width(view, name, k, true) + T3Style::CAPTION_GAP * k
          end
          dots.each do |d|
            s = T3Style::STATE_DOT * k
            view.drawing_color = color(d, alpha)
            view.draw2d(GL_POLYGON, rounded(tx, y + (h - s) / 2, s, s, s / 2))
            tx += s + 2 * k
          end
          tx += 3 * k if dots.any?
          view.draw_text(Geom::Point3d.new(tx, ty, 0), caption, text_opts(k, false, cap)) if caption && !caption.empty?
          w
        end

        def pill_width(view, name, caption, dots, k)
          w = 2 * T3Style::LABEL_PAD_X * k
          w += text_width(view, name, k, true) unless name.to_s.empty?
          w += T3Style::CAPTION_GAP * k if !name.to_s.empty? && (dots.positive? || caption)
          w += dots * (T3Style::STATE_DOT + 2) * k + 3 * k if dots.positive?
          w += text_width(view, caption, k, false) if caption && !caption.empty?
          w.ceil
        end

        def caption_of(c)
          case c.state
          when :thinking then T3Style::THINKING_CAPTION
          when :idle then nil
          when :failed then c.text.start_with?('Failed') ? c.text : "Failed: #{c.text.empty? ? 'error' : c.text}"
          else c.text
          end
        end

        def lead(c, dark)
          case c.state
          when :done then T3Style.palette(dark)[:ok]
          when :failed then T3Style.palette(dark)[:bad]
          when :waiting, :paused then T3Style.palette(dark)[:warn]
          when :working then ink(c.color, dark)
          end
        end

        # Where a cursor's tip is now: on its legs (eased hops, straight drawing), in screen px.
        def tip(view, c, now)
          leg = c.legs.find { |l| now < l[:start] + l[:ms] / 1000.0 }
          return view.screen_coords(c.at) unless leg

          a = view.screen_coords(leg[:from])
          b = view.screen_coords(leg[:to])
          t = [[(now - leg[:start]) * 1000.0 / leg[:ms], 0].max, 1].min
          t = t < 0.5 ? 4 * t**3 : 1 - ((-2 * t + 2)**3) / 2 unless leg[:draw]
          Geom::Point3d.new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, 0)
        end

        def target_px(view, c)
          return -1 unless c.size

          pts = (0..7).map { |i| view.screen_coords(c.size.corner(i)) }
          [pts.map(&:x).max - pts.map(&:x).min, pts.map(&:y).max - pts.map(&:y).min].max / scale
        end

        # The darts and labels: T3Style.layout decides each label's length and place, and the group chips, every frame.
        def cursors(view, now, dark, k)
          return if @cursors.empty?

          items = @cursors.values.map do |c|
            p = tip(view, c, now)
            cap = caption_of(c)
            dot = lead(c, dark) ? 1 : 0
            { key: c.name, slot: c.slot, x: p.x / k, y: p.y / k, target_px: target_px(view, c),
              full_w: pill_width(view, c.name, cap, cap ? dot : 0, k) / k, name_w: pill_width(view, c.name, nil, 0, k) / k }
          end
          chips = T3Style.layout(items, view.vpwidth / k, view.vpheight / k, ->(t) { text_width(view, t, k, true) / k })
          items.each do |it|
            c = @cursors[it[:key]]
            alpha = c.state == :idle && (now - c.seen) > T3Style::IDLE_FADE_S ? T3Style::IDLE_OPACITY : 1.0
            ox = (it[:x] + it[:dart_dx]) * k
            oy = (it[:y] + it[:dart_dy]) * k
            d = T3Style::DART
            view.drawing_color = color(ink(c.color, dark), alpha)
            view.draw2d(GL_POLYGON, (0..3).map { |i| Geom::Point3d.new(ox + d[2 * i] * k, oy + d[2 * i + 1] * k, 0) })
            next if it[:in_chip]

            cap = caption_of(c)
            case it[:level]
            when 'full'
              dot = lead(c, dark)
              pill(view, it[:label_x] * k, it[:label_y] * k, c.name, cap, dot && cap ? [dot] : [], dark, alpha)
            when 'name' then pill(view, it[:label_x] * k, it[:label_y] * k, c.name, nil, [], dark, alpha)
            else initial(view, it[:label_x] * k, it[:label_y] * k, T3Style.initial(c.name), dark, alpha, k)
            end
          end
          chips.each do |ch|
            dots = ch[:keys].map { |key| ink(@cursors[key].color, dark) }
            pill(view, ch[:x] * k, ch[:y] * k, '', ch[:text], dots, dark, 1.0)
          end
        end

        def initial(view, x, y, letter, dark, alpha, k)
          bg, fg, = T3Style.pill(dark)
          h = T3Style::LABEL_H * k
          view.drawing_color = color(bg, alpha)
          view.draw2d(GL_POLYGON, rounded(x, y, h, h, h / 2.0))
          w = text_width(view, letter, k, true)
          view.draw_text(Geom::Point3d.new(x + (h - w) / 2, y + (h - T3Style::LABEL_FONT * k * 1.05) / 2, 0), letter, text_opts(k, true, fg))
        end

        # ---------------------------------------------------------------- timers

        def start_timers
          @anim ||= UI.start_timer(1.0 / T3Style::MAX_FPS, true) { animate }
          @slow ||= UI.start_timer(0.5, true) { age }
        end

        def stop_timers
          UI.stop_timer(@anim) if @anim
          UI.stop_timer(@slow) if @slow
          @anim = @slow = nil
        end

        # While something moves, pulses or highlights: redraw; then this timer stops (no work while nothing moves).
        def animate
          now = Time.now
          @cursors.each_value do |c|
            next unless c.pulse_at && now >= c.pulse_at

            @pulses << { at: c.at, start: now, color: c.color }
            c.pulse_at = nil
          end
          @pulses.reject! { |pu| now - pu[:start] > T3Style::PULSE_MS / 1000.0 }
          moving = @pulses.any? || @cursors.each_value.any? { |c| c.pulse_at || c.legs.any? { |l| now < l[:start] + l[:ms] / 1000.0 } } ||
                   @boxes.any? { |b| now < b[:start] + T3Style::HIGHLIGHT_MS / 1000.0 }
          invalidate
          return if moving

          UI.stop_timer(@anim) if @anim
          @anim = nil
        rescue StandardError => e
          Log.error("overlay animate: #{e.message}")
        end

        # Every 0.5 s while a cursor is on the model: result → thinking → idle (name only, faded) → gone; boxes go.
        def age
          now = Time.now
          changed = false
          if @boxes.any? { |b| now > b[:until] }
            @boxes.reject! { |b| now > b[:until] }
            changed = true
          end
          @cursors.delete_if do |_name, c|
            quiet = now - c.seen
            busy = %i[working waiting].include?(c.state)
            if c.state == :done && now - c.since > T3Style::RESULT_S
              c.state = quiet < AgentCursors::THINK_S ? :thinking : :idle
              c.since = now
              changed = true
            elsif c.state == :thinking && quiet > AgentCursors::THINK_S
              c.state = :idle
              changed = true
            end
            changed ||= c.state == :idle && quiet > T3Style::IDLE_FADE_S && quiet < T3Style::IDLE_FADE_S + 0.6
            gone = !busy && quiet > T3Style::IDLE_HIDE_S
            changed ||= gone
            gone
          end
          invalidate if changed
          stop_timers if @cursors.empty? && @boxes.empty? && @pulses.empty?
        rescue StandardError => e
          Log.error("overlay age: #{e.message}")
        end
      end
    end
  end
end
