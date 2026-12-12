require "faraday"

class FaradayService
  def self.tasks
    key = ENV.fetch("WORKER_KEY", "").strip
    file = ENV["WORKER_KEY_FILE"]
    key = File.read(file).strip if key.empty? && !file.to_s.strip.empty?
    raise ArgumentError, "WORKER_KEY skal være mindst 32 tegn." if key.length < 32
    url = "http://#{ENV.fetch('API_HOST', 'uptimedaddy-api')}:#{ENV.fetch('PORT_WEBSITES', '8080')}"
    # Never follow redirects with the worker credential.
    client = Faraday.new(url: url, request: { timeout: 10, open_timeout: 3 })
    response = client.get("/api/Monitors") { |req| req.headers["X-Worker-Key"] = key }
    raise "API svarede HTTP #{response.status}" unless response.status == 200
    JSON.parse(response.body)
  end
end
