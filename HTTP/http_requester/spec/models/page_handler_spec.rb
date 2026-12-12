require "spec_helper"
require_relative "../../lib/models/page_handler"
require_relative "../../lib/models/page"

RSpec.describe PageHandler do
  let(:a) { { "version" => 2, "id" => 1, "fullUrl" => "https://example.test/", "configVersion" => 1, "intervalTime" => 60 } }
  let(:b) { a.merge("id" => 2, "keyword" => "Log ind") }
  let(:handler) { PageHandler.new }

  it "planlægger hvert krav til samme adresse separat" do
    handler.synchronize([a, b])
    expect(handler.due(0).map(&:task)).to eq([a, b])
  end

  it "starter ikke to målinger samtidig og bevarer interval efter genindlæsning" do
    handler.synchronize([a])
    page = handler.due(0).first
    handler.synchronize([a])
    expect(handler.due(60)).to be_empty
    handler.complete(page)
    expect(handler.due(59)).to be_empty
    expect(handler.due(60)).to eq([page])
  end

  it "henter ændrede intervaller og fjernede tjek efter afbrydelse" do
    handler.synchronize([a, b])
    pending = handler.due(0)
    handler.synchronize([b.merge("configVersion" => 2, "intervalTime" => 10)])
    expect(pending.none? { |job| handler.current?(job) }).to be true
    expect(handler.due(1).map(&:interval_time)).to eq([10])
  end
end
