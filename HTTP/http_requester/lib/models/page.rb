require "securerandom"
require "time"

class Page
  attr_reader :task, :id, :interval_time
  attr_accessor :next_check, :running

  def initialize(task)
    raise ArgumentError, "Ukendt opgaveformat." unless task.fetch("version") == 2
    @task = task
    @id = task.fetch("id")
    @interval_time = task.fetch("intervalTime")
    @next_check = 0
    @running = false
  end

  def same_job?(row)
    row["configVersion"] == task["configVersion"] && row["fullUrl"] == task["fullUrl"]
  end

  def measurement(result)
    { version: 2, pages: [{ id: id, monitor_id: task.fetch("monitorId"),
      config_version: task.fetch("configVersion"), interval_seconds: interval_time,
      measured_at: Time.now.utc.iso8601(6), sample_id: SecureRandom.uuid, response: result }] }
  end
end
