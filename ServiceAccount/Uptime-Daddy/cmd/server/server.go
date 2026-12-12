package main

import (
	"errors"
	"log"
	"net/http"
	"os"

	"github.com/Mercantec-GHC/h5-h5-projekt-template/Uptime-Daddy/db"

	"github.com/Mercantec-GHC/h5-h5-projekt-template/Uptime-Daddy/models"

	"github.com/joho/godotenv"
)

func main() {
	if err := godotenv.Load(".env"); err != nil && !errors.Is(err, os.ErrNotExist) {
		log.Fatalf("loading .env: %v", err)
	}

	port := os.Getenv("PORT")

	if err := db.Connect(); err != nil {
		log.Fatal("Failed to connect to DB:", err)
	}

	if err := db.DB.AutoMigrate(&models.Accounts{}); err != nil {
		log.Fatal("Failed to migrate DB:", err)
	}

	mux := http.NewServeMux()
	mux.HandleFunc("/health", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodGet {
			http.Error(w, "method not allowed", http.StatusMethodNotAllowed)
			return
		}
		w.WriteHeader(http.StatusOK)
	})
	// Browser logins now go directly to Mercantec Auth. This internal
	// service owns only the legacy accounts schema and readiness check.

	log.Printf("Server running on %s", port)
	if err := http.ListenAndServe(port, mux); err != nil {
		log.Fatal("Server failed:", err)
	}
}
