# Agent Cursors on the model, no SketchUp: T3Style.layout gives the results in tests/cursor_layout_cases.json (written by
# tests/test_cursor_layout.py; the same file the C# CursorLayout in T3Lab Revit / CAD MCP is checked against).
#   ruby tests/test_cursor_layout.rb
require 'json'
require_relative '../src/t3lab_sketchup_mcp/t3style'

$failed = 0
def check(label, ok, detail = '')
  puts((ok ? 'PASS ' : 'FAIL ') + label + (ok ? '' : "  -> #{detail}"))
  $failed += 1 unless ok
end

S = T3Lab::SketchUpMCP::T3Style
near = ->(a, b) { b.is_a?(Numeric) && (a.to_f - b).abs < 0.02 }

check('full / name threshold', S.level_for(S::FULL_LABEL_MIN_PX) == 'full' && S.level_for(S::FULL_LABEL_MIN_PX - 0.1) == 'name')
check('name / initial threshold', S.level_for(S::NAME_LABEL_MIN_PX) == 'name' && S.level_for(S::NAME_LABEL_MIN_PX - 0.1) == 'initial')
check('night colour of the external agent', S.on_canvas(S::EXTERNAL, true) == '#F08A33' && S.on_canvas(S::EXTERNAL, false) == S::EXTERNAL)
check('pill inverse to the canvas', S.pill(true)[0] == '#F4F4F5' && S.pill(false)[0] == '#0A0A0A')

cases = JSON.parse(File.read(File.join(__dir__, 'cursor_layout_cases.json'), encoding: 'UTF-8'))['cases']
cases.each do |c|
  items = c['given'].map { |g| g.transform_keys(&:to_sym) }
  per = c['chip_char_px']
  chips = S.layout(items, c['view_w'], c['view_h'], ->(t) { t.length * per })
  ok = true
  c['expected']['items'].each do |w|
    it = items.find { |i| i[:key] == w['key'] }
    ok &&= it && it[:level] == w['level'] && it[:in_chip] == w['in_chip'] && it[:group] == w['group'] &&
           near.call(it[:dart_dx], w['dart_dx']) && near.call(it[:dart_dy], w['dart_dy'])
    next if !it || it[:in_chip]

    ok &&= near.call(it[:label_x], w['label_x']) && near.call(it[:label_y], w['label_y']) && near.call(it[:label_w], w['label_w'])
  end
  want = c['expected']['chips']
  ok &&= want.length == chips.length
  chips.each_with_index do |ch, i|
    ok &&= near.call(ch[:x], want[i]['x']) && near.call(ch[:y], want[i]['y']) && near.call(ch[:w], want[i]['w']) &&
           ch[:text] == want[i]['text'] && ch[:keys] == want[i]['keys']
  end
  check("cases file: #{c['name']}", ok, items.inspect)
end

puts($failed.zero? ? 'all ok' : "#{$failed} failure(s)")
exit($failed.zero? ? 0 : 1)
