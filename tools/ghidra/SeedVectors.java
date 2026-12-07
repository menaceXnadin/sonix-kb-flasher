// Ghidra pre-script for raw Sonix SN32F2xx (Cortex-M0) firmware images loaded at address 0.
// Sets Thumb mode for the whole image and creates a function at every vector-table entry
// (reset + interrupts), so auto-analysis has real starting points.
// Usage: analyzeHeadless <proj> <name> -import fw.bin -processor ARM:LE:32:Cortex
//        -loader BinaryLoader -loader-baseAddr 0 -scriptPath tools/ghidra -preScript SeedVectors.java
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.*;
import ghidra.program.model.lang.*;
import java.math.BigInteger;

public class SeedVectors extends GhidraScript {
  @Override
  public void run() throws Exception {
    var mem = currentProgram.getMemory();
    Register tmode = currentProgram.getRegister("TMode");
    var blk = mem.getBlocks()[0];
    long end = blk.getEnd().getOffset();
    currentProgram.getProgramContext().setValue(tmode, blk.getStart(), blk.getEnd(), BigInteger.ONE);
    createDWord(toAddr(0));                       // initial stack pointer
    for (int i = 1; i < 48; i++) {                // Cortex-M0: 16 system + up to 32 IRQ vectors
      long v = mem.getInt(toAddr(i * 4)) & 0xffffffffL;
      createDWord(toAddr(i * 4));
      if (v == 0 || v == 0xffffffffL || (v & 1) == 0 || (v & ~1L) > end) continue;   // Thumb targets inside the image only
      Address a = toAddr(v & ~1L);
      disassemble(a);
      if (getFunctionAt(a) == null) createFunction(a, "VEC" + i + "_Handler");
    }
  }
}
