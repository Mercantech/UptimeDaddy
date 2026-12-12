require "spec_helper"
require_relative "../../lib/models/page"

RSpec.describe Page do
  let(:page) { Page.new({ "version" => 2, "id" => 3, "monitorId" => 11, "intervalTime" => 60, "configVersion" => 9 }) }

  it "giver hver måling eget id, tidspunkt, monitor og version" do
    a, b = 2.times.map { page.measurement({})[:pages][0] }
    expect(a).to include(id: 3, monitor_id: 11, config_version: 9, interval_seconds: 60)
    expect(a[:sample_id]).not_to eq(b[:sample_id])
    expect(Time.iso8601(a[:measured_at]).utc?).to be true
  end

  it "afviser ukendte versioner" do
    expect { Page.new({ "version" => 3 }) }.to raise_error(ArgumentError)
  end
end
