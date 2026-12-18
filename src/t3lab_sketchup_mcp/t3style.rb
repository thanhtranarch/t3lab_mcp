# How Agent Cursors looks and speaks: the same palettes, action / agent colours and words as T3Style.cs in
# T3Lab Revit MCP and T3Lab CAD MCP (and t3lab-revit-api core/agent_cursors.py), and the cursor on the model (dart, label
# pill, zoomed-out thresholds, gesture timings, label layout) as T3Style.cs / CursorLayout.cs / t3lab_agent_bar.py. Change them together.
# Colours are T3 Lattice (T3Lab Harness design/design-system/tokens.css): LIGHT = Paper, DARK = Night; accent is the primary
# ink, not orange. Orange marks an external AI app's cursor; the brand orange is the logo's signal dot only.
module T3Lab
  module SketchUpMCP
    module T3Style
      LIGHT = {
        bg: '#FFFFFF', card: '#F5F5F5', line: '#EBEBEB', text: '#0A0A0A', text2: '#52525B', muted: '#5F5F69',
        faint: '#7A7A84', accent: '#0A0A0A', ok: '#2E9A41', bad: '#D93A2B', warn: '#B08F00', info: '#0B9DB8', track: '#E3E3E3'
      }.freeze
      DARK = {
        bg: '#141416', card: '#1B1B1E', line: '#222226', text: '#ECECEF', text2: '#A1A1AA', muted: '#8B8B95',
        faint: '#6E6E78', accent: '#F4F4F5', ok: '#5ACB6A', bad: '#F0503F', warn: '#EFD443', info: '#3FD0E8', track: '#2E2E33'
      }.freeze
      SIGNAL = '#EA680C'.freeze

      ACTIONS = {
        'create' => '#2E9A41', 'modify' => '#2563EB', 'delete' => '#D93A2B', 'view' => '#6E4FD6',
        'file' => '#0B9DB8', 'code' => '#B08F00', 'read' => '#7A7A84'
      }.freeze

      # External AI app (data-5), T3Lab Harness (coordinator cyan), no name; a second agent at the same time: a spare
      # (never orange, red or cyan).
      EXTERNAL = '#D2681A'.freeze
      HARNESS = '#0B9DB8'.freeze
      NEUTRAL = '#7A7A84'.freeze
      SPARE = %w[#2563EB #6E4FD6 #C42B7E #2E9A41 #B08F00].freeze

      TITLE = 'T3Lab Agent Cursors'.freeze
      EMPTY = 'Waiting for an AI app'.freeze
      PAUSED_NOTE = 'Paused: AI changes are refused until you press Resume. Read-only tools still run.'.freeze
      # Rows: the bar keeps FEED_SIZE steps and FILES_MAX files; FEED_SHOWN / FILES_SHOWN rows show, the rest scroll
      # (t3lab-revit-api 2026-12-02: every file listed, earlier steps a scroll away).
      FEED_SIZE = 30
      FEED_SHOWN = 6
      FILES_MAX = 30
      FILES_SHOWN = 5
      AGENT_ROWS = 3

      def self.empty_hint(host)
        "When Claude, ChatGPT, Cursor or another AI app works in #{host} through T3Lab MCP, each step shows here."
      end

      # Display name and colour of an AI app from its MCP clientInfo.name (same rules as T3Style.Agent): orange for an
      # external app, cyan for T3Lab Harness, grey for no name.
      def self.agent(client_name)
        key = client_name.to_s.strip
        key = 'ai' if key.empty?
        lower = key.downcase
        return ['T3Lab Harness', HARNESS] if ['t3lab harness', 't3lab-harness', 't3lab_harness'].any? { |w| lower.include?(w) }
        return ['Claude Code', EXTERNAL] if lower.include?('claude-code') || lower == 'claude code'
        return ['Claude', EXTERNAL] if lower.include?('claude')
        return ['Cursor', EXTERNAL] if lower.include?('cursor')
        return ['ChatGPT', EXTERNAL] if %w[codex openai chatgpt].any? { |w| lower.include?(w) }
        return ['Gemini', EXTERNAL] if %w[gemini antigravity].any? { |w| lower.include?(w) }
        return ['Copilot', EXTERNAL] if ['copilot', 'vscode', 'visual studio'].any? { |w| lower.include?(w) }
        return ['Windsurf', EXTERNAL] if %w[windsurf cascade].any? { |w| lower.include?(w) }
        return ['AI', NEUTRAL] if key == 'ai'
        [key.length > 16 ? key[0, 16] : key, EXTERNAL]
      end

      def self.extra(name, n)
        SPARE[(stable_hash(name) + n) % SPARE.length]
      end

      # T3Style.Distinct: its own colour (n = 1) unless a live agent has it, else the first free spare, so two agents at
      # the same time never share a colour.
      def self.distinct(wanted, name, n, used)
        return wanted if n == 1 && !used.include?(wanted)

        start = (stable_hash(name) + n) % SPARE.length
        SPARE.length.times do |i|
          c = SPARE[(start + i) % SPARE.length]
          return c unless used.include?(c)
        end
        extra(name, n)
      end

      # Same number as T3Style.StableHash in C#.
      def self.stable_hash(s)
        h = 17
        s.each_char { |c| h = (h * 31 + c.ord) & 0xFFFFFFFF }
        h -= 0x100000000 if h >= 0x80000000
        h & 0x7FFFFFFF
      end

      def self.palette(dark)
        dark ? DARK : LIGHT
      end

      # ---------------------------------------------------------------- the cursor on the model
      # Approved 2026-12-17 (docs/agent-cursors-ui.md §8): the same numbers as T3Style.cs and t3lab_agent_bar.py. Screen px.
      DART = [0, 0, 13, 5.2, 6.6, 6.6, 5.2, 13].freeze
      DART_SIZE = 13
      LABEL_DX = 14
      LABEL_DY = 12
      LABEL_H = 19
      LABEL_PAD_X = 9
      CAPTION_GAP = 6
      LABEL_FONT = 11
      STATE_DOT = 6
      LABEL_GAP = 4
      BOX_STROKE = 1.5
      BOX_PAD = 4
      BOX_FILL_ALPHA = 0x14
      FULL_LABEL_MIN_PX = 48   # the element worked on is at least this big on screen: name + caption
      NAME_LABEL_MIN_PX = 14   # at least this: the name only; smaller: the initial only
      CLUSTER_PX = 28
      FAN_PX = 7
      STACK_GAP = 3
      STACK_MAX = 3
      FORCE_ROWS = 6
      GLIDE_MS = 650
      HOP_MS = 380
      PULSE_MS = 450
      PULSE_FROM_PX = 3
      PULSE_TO_PX = 18
      HIGHLIGHT_MS = 700
      BOX_HOLD_S = 3.5
      RESULT_S = 2.5
      IDLE_FADE_S = 6
      IDLE_OPACITY = 0.45
      IDLE_HIDE_S = 30
      MAX_FPS = 30
      LEVELS = %w[full name initial].freeze

      NIGHT_OF = {
        '#0B9DB8' => '#3FD0E8', '#C42B7E' => '#E8509E', '#B08F00' => '#EFD443', '#2E9A41' => '#5ACB6A', '#D2681A' => '#F08A33',
        '#6E4FD6' => '#9D7CF4', '#2563EB' => '#4E8EF7', '#D93A2B' => '#F0503F', '#7A7A84' => '#8B8B94'
      }.freeze

      # A colour as it shows on the canvas: the Paper value on a light canvas, its Night value on a dark one.
      def self.on_canvas(color, dark_canvas)
        dark_canvas ? (NIGHT_OF[color.to_s.upcase] || color) : color
      end

      # The label pill, inverse to the canvas: [background, name, caption].
      def self.pill(dark_canvas)
        dark_canvas ? %w[#F4F4F5 #0A0A0A #52525B] : %w[#0A0A0A #ECECEF #A1A1AA]
      end

      THINKING_CAPTION = 'Thinking ···'.freeze
      PAUSED_CAPTION = 'Paused by you'.freeze
      HEADING = 'Agent Cursors'.freeze

      def self.waiting_caption(host, seconds)
        "Waiting for #{host} #{[seconds.to_i, 0].max} s"
      end

      def self.failed_caption(error)
        "Failed: #{error.to_s.strip.empty? ? 'error' : error.to_s.strip}"
      end

      # A box's label: "Created · Wall 3450 × 200", "Changed · …", "Deleted" (T3Style.BoxCaption).
      def self.box_caption(action, subject)
        verb = { 'create' => 'Created', 'delete' => 'Deleted', 'read' => '', 'view' => '' }.fetch(action.to_s.downcase, 'Changed')
        return verb.empty? ? 'Selected' : verb if subject.to_s.empty? || action.to_s.downcase == 'delete'

        verb.empty? ? subject.to_s : "#{verb} · #{subject}"
      end

      def self.initial(name)
        n = name.to_s.strip
        n.empty? ? '?' : n[0].upcase
      end

      def self.level_for(target_px)
        return 'full' if target_px.nil? || target_px.negative? || target_px >= FULL_LABEL_MIN_PX

        target_px >= NAME_LABEL_MIN_PX ? 'name' : 'initial'
      end

      # CursorLayout.Arrange (C#) / cursor_layout (Python): items are hashes with :key, :slot, :x, :y (tip, screen px),
      # :target_px (-1 = unknown), :full_w, :name_w. Sets :level, :in_chip, :group, :dart_dx, :dart_dy, :label_x, :label_y,
      # :label_w on each and returns the group chips [{x:, y:, w:, text:, keys:}]. chip_width measures a chip's text.
      def self.layout(items, view_w = 0, view_h = 0, chip_width = ->(t) { t.length * 6.2 })
        ordered = items.sort_by { |i| [i[:slot], i[:key].to_s] }
        ordered.each do |it|
          it.merge!(level: level_for(it[:target_px]), in_chip: false, group: -1, dart_dx: 0.0, dart_dy: 0.0)
          it[:initial_w] ||= LABEL_H
        end
        groups = []
        ordered.each do |it|
          g = groups.find { |gr| Math.sqrt((gr[0][:x] - it[:x])**2 + (gr[0][:y] - it[:y])**2) < CLUSTER_PX }
          groups << (g = []) unless g
          it[:group] = groups.index(g)
          g << it
        end
        placed = []
        chips = []
        free = lambda do |b|
          inside = view_w <= 0 || view_h <= 0 || (b[0] >= 0 && b[1] >= 0 && b[2] <= view_w && b[3] <= view_h)
          inside && placed.none? { |p| b[0] < p[2] && p[0] < b[2] && b[1] < p[3] && p[1] < b[3] }
        end
        place = lambda do |x, y, w, h, force|
          right = x + LABEL_DX
          left = x - LABEL_GAP - w
          below = y + LABEL_DY
          above = y - LABEL_GAP - h
          [[right, below], [right, above], [left, below], [left, above]].each do |lx, ly|
            b = [lx, ly, lx + w, ly + h]
            return b if free.call(b)
          end
          return nil unless force

          (1..FORCE_ROWS).each do |k|
            step = k * (h + STACK_GAP)
            [[right, below + step], [right, above - step], [left, below + step], [left, above - step]].each do |lx, ly|
              b = [lx, ly, lx + w, ly + h]
              return b if free.call(b)
            end
          end
          [right, below, right + w, below + h]
        end
        width = ->(it, level) { level == 'full' ? it[:full_w] : level == 'name' ? it[:name_w] : it[:initial_w] }
        groups.each do |g|
          a = g[0]
          if g.length > 1
            g.each_with_index do |it, i|
              it[:dart_dx] = a[:x] + i * FAN_PX - it[:x]
              it[:dart_dy] = a[:y] - it[:y]
            end
          end
          fan = (g.length - 1) * FAN_PX
          if g.length == 1
            LEVELS[LEVELS.index(a[:level])..-1].each do |level|
              b = place.call(a[:x] + a[:dart_dx], a[:y] + a[:dart_dy], width.call(a, level), LABEL_H, level == 'initial')
              next unless b

              a.merge!(level: level, label_x: b[0], label_y: b[1], label_w: width.call(a, level))
              placed << b
              break
            end
            next
          end
          if g.length <= STACK_MAX && g.all? { |it| it[:level] == 'full' }
            w = g.map { |it| it[:full_w] }.max
            h = g.length * LABEL_H + (g.length - 1) * STACK_GAP
            b = place.call(a[:x] + fan, a[:y], w, h, false)
            if b
              g.each_with_index do |it, i|
                it.merge!(level: 'full', label_x: b[0], label_y: b[1] + i * (LABEL_H + STACK_GAP), label_w: it[:full_w])
              end
              placed << b
              next
            end
          end
          text = "#{g.length} agents"
          cw = (chip_width.call(text) + 2 * LABEL_PAD_X + g.length * (STATE_DOT + 2)).ceil
          g.each { |it| it[:in_chip] = true }
          b = place.call(a[:x] + fan, a[:y], cw, LABEL_H, true)
          placed << b
          chips << { x: b[0], y: b[1], w: cw, text: text, keys: g.map { |it| it[:key] } }
        end
        chips
      end
    end
  end
end
