import HealthCard from "./HealthCard.jsx";
import SearchBox from "./SearchBox.jsx";

export default function App() {
  return (
    <main style={{ fontFamily: "system-ui, sans-serif", maxWidth: 760, margin: "40px auto" }}>
      <h1>FDE Lab</h1>
      <p>This page grows lab by lab. Lab 0 adds a health card, Lab 1 adds semantic search.</p>
      <HealthCard />
      <SearchBox />
    </main>
  );
}
