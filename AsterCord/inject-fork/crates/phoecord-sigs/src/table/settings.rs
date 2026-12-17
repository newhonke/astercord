//! The settings sidebar's names of `signatures/phoenix.toml` (PhoeCord's settings section, 2.3.24)
//! and the layout of a page row's click closure, found from the sidebar's render.
//!
//! The render builds one row per page in a loop: it clones the view's weak handle
//! (`settings_sidebar_clone_weak`), clones its context (`settings_sidebar_clone_context`) into a
//! closure on the stack, puts the weak handle and the page byte after it, and hands a pointer to
//! the closure to the page row builder (`settings_sidebar_row`), which copies the closure into a
//! box and stores the box and its vtable (`settings_sidebar_row_vtable`) at the row's click.
//! On 0.1.0.2498 each value equals the AOB table's.

use crate::{
    Found,
    index::{Func, Index, Op, Reg, Step, Value, flow::Val},
    locate::{self, regs_of, settings::SidebarRows},
};

/// The click closure of a page row (`hooks::settings_sidebar::CaptureLayout` in the loader).
#[derive(Debug, Clone, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub struct Captures {
    /// The closure's size, which the row builder copies into its box.
    pub len: usize,
    /// Where the weak handle starts: the context's size.
    pub weak: usize,
    /// The page byte.
    pub page: usize,
    /// The context's counted pointers, the ones its clone increments.
    pub counted: Vec<usize>,
}

/// A positive structural match for the inlined form, distinct from an unknown layout.
pub const INLINED_CONTEXT: &str = "the context clone is inlined into the sidebar render";

/// The largest closure a page row builder copies.
const MAX_CLOSURE: usize = 0x100;
/// The largest page row builder.
const MAX_BUILDER: usize = 0x400;
/// The largest context clone.
const MAX_CLONE: usize = 0x100;
/// How many calls before the row builder's the clones are looked for.
const LOOP_CALLS: usize = 24;

/// What the render's page loop is made of.
struct PageLoop {
    row: usize,
    vtable: usize,
    closure_len: usize,
    clone_context: Option<usize>,
    counted: Vec<usize>,
    clone_weak: usize,
    weak: usize,
    page: usize,
}

/// `settings_sidebar_row`, `settings_sidebar_row_vtable`, `settings_sidebar_clone_context` and
/// `settings_sidebar_clone_weak`, with their RVAs (`rva` turns an address into one), or why each
/// missed. `settings_sidebar_list` is left out: 2.0.x inlines it into the render (see
/// [`list_inlined`]).
pub fn names(ix: &Index<'_>, rva: &dyn Fn(usize) -> usize) -> Vec<(String, Found<usize>)> {
    let found = page_loop(ix);
    let pick = |f: fn(&PageLoop) -> usize| found.as_ref().map(f).map(rva).map_err(Clone::clone);
    vec![
        ("settings_sidebar_row".to_owned(), pick(|l| l.row)),
        ("settings_sidebar_row_vtable".to_owned(), pick(|l| l.vtable)),
        (
            "settings_sidebar_clone_context".to_owned(),
            found.as_ref().map_err(Clone::clone).and_then(|l| {
                l.clone_context
                    .map(rva)
                    .ok_or_else(|| INLINED_CONTEXT.to_owned())
            }),
        ),
        (
            "settings_sidebar_clone_weak".to_owned(),
            pick(|l| l.clone_weak),
        ),
        ("settings_sidebar_list".to_owned(), list(ix).map(rva)),
    ]
}

/// The layout of a page row's click closure.
pub fn captures(ix: &Index<'_>) -> Found<Captures> {
    let found = page_loop(ix)?;
    if !(found.weak < found.page && found.page < found.closure_len) {
        return Err(format!(
            "page +{:#x} is not between the weak handle +{:#x} and the end {:#x}",
            found.page, found.weak, found.closure_len
        ));
    }
    Ok(Captures {
        len: found.closure_len,
        weak: found.weak,
        page: found.page,
        counted: found.counted,
    })
}

fn rows(ix: &Index<'_>) -> Found<SidebarRows> {
    let section = locate::settings::settings_section(ix)?;
    locate::settings::settings_sidebar_rows(ix, section.page_offset)
}

/// Both helpers name the same item size. Check where the move occurs too.
pub fn push_grow_only(ix: &Index<'_>) -> Found<bool> {
    let rows = rows(ix)?;
    if rows.entry_size != 0xa8 {
        return Err(format!("unexpected sidebar item size {:#x}", rows.entry_size));
    }
    let render = ix.func(rows.sidebar)?.steps();
    let copy = locate::menu::inlined_push(ix, &render, rows.push);
    classify_push(ix, &ix.func(rows.push)?.steps(), copy)
}

fn classify_push(ix: &Index<'_>, helper: &[Step], caller_copy: Option<u64>) -> Found<bool> {
    let before_call = helper.iter().take_while(|s| !matches!(s.op, Op::Call(_)));
    let has = |op| before_call.clone().any(|s| s.op == op);
    let size = Op::Store {
        base: ix.isa.sp(),
        offset: 0x20,
        value: Value::Imm(0xa8),
        size: 8,
    };
    if caller_copy.is_some() || has(size) {
        // Win64 RawVecInner::grow_amortized(self, cap, 1, align, size).
        if caller_copy == Some(0xa8)
            && matches!(ix.isa, crate::index::Isa::X86_64 { win64: true })
            && has(size)
            && has(Op::Load {
                reg: 2,
                base: 1,
                offset: 0,
                size: 8,
            })
            && has(Op::Imm { reg: 8, value: 1 })
            && has(Op::Imm { reg: 9, value: 8 })
            && helper.iter().any(|s| matches!(s.op, Op::Call(_)))
        {
            return Ok(true);
        }
        return Err("unverified sidebar growth or caller copy".into());
    }

    // A complete push passes ITEM_LEN to its own copy and writes Vec::len.
    let len = ix.isa.arg(2).ok_or("no copy length register")?;
    let copies = helper.iter().enumerate().any(|(at, s)| {
        matches!(s.op, Op::Call(_))
            && helper[..at]
                .iter()
                .rev()
                .take(6)
                .take_while(|s| !matches!(s.op, Op::Call(_)))
                .any(|s| s.op == Op::Imm { reg: len, value: 0xa8 })
    });
    let stores_len = helper.iter().any(|s| {
        matches!(s.op, Op::Store {
            offset: 16,
            size: 8,
            value: Value::Reg(_),
            ..
        })
    });
    if copies && stores_len {
        return Ok(false);
    }
    Err("unrecognized sidebar push ABI".into())
}

/// `settings_sidebar_list`: the function the render hands its finished list to. 0.1.0.2498 calls
/// a small wrapper that makes the list's `dyn` call; 2.0.x inlines that wrapper, so there is no
/// function to hook ([`list_inlined`] tells which).
fn list(ix: &Index<'_>) -> Found<usize> {
    let rows = rows(ix)?;
    let render = ix.func(rows.sidebar)?;
    let calls = render.calls_at();
    let last_push = calls
        .iter()
        .rposition(|&(_, callee)| callee == rows.push)
        .ok_or("the render pushes no row")?;
    // The one direct call after Log Out's push that takes the `dyn` and passes the list on
    // through a vtable call of its own.
    let mut found = calls[last_push + 1..]
        .iter()
        .map(|&(_, callee)| callee)
        .filter(|&callee| {
            ix.func(callee)
                .is_ok_and(|func| func.size() <= 0x200 && dyn_call(ix, &func))
        })
        .collect::<Vec<_>>();
    found.sort_unstable();
    found.dedup();
    match found[..] {
        [] => Err(list_inlined(ix, &render, calls[last_push].0)),
        _ => crate::one("the settings sidebar list", &found),
    }
}

/// Whether `func` is the list's wrapper: its head reads the `Option<Rc<dyn _>>` it is handed in
/// its second argument (the pointer at `+0`, the vtable at `+0x10`), and it calls a method of
/// that vtable far into it (`mov rax, [rax + 0x168]` on 0.1.0.2498) through a register.
fn dyn_call(ix: &Index<'_>, func: &Func<'_>) -> bool {
    const HEAD: usize = 24;
    let Some(arg) = ix.isa.arg(1) else {
        return false;
    };
    let steps = func.steps();
    let head = &steps[..steps.len().min(HEAD)];
    let reads = |at: isize| {
        head.iter().any(|step| {
            matches!(step.op, Op::Load { base, offset, size: 8, .. } if base == arg && offset == at)
        })
    };
    let method = steps.iter().any(|step| {
        matches!(step.op, Op::Load { reg, base, offset, size: 8 } if reg == base && offset >= 0x100)
    });
    reads(0) && reads(0x10) && method && !indirect_calls(ix, &steps).is_empty()
}

/// The `call [mem]` and `call reg` among `steps`, Control Flow Guard's dispatch included.
fn indirect_calls(ix: &Index<'_>, steps: &[Step]) -> Vec<usize> {
    steps
        .iter()
        .filter(|step| {
            ix.image
                .read(step.at, usize::from(step.len))
                .is_some_and(|code| {
                    let insn = iced_x86::Decoder::with_ip(64, code, step.at as u64, 0).decode();
                    insn.mnemonic() == iced_x86::Mnemonic::Call
                        && insn.op0_kind() != iced_x86::OpKind::NearBranch64
                })
        })
        .map(|step| step.at)
        .collect()
}

/// Where 2.0.x makes the list's `dyn` call in the render itself, which [`list`] misses: the
/// indirect call (Control Flow Guard's dispatch, the method in `rax`) whose fifth argument (the
/// first on the stack) is a copy of the item list the render pushed its rows into. Its
/// arguments are those 0.1.0.2498's wrapper passes the method: `(out, data, vtable, &_, &items,
/// window, cx)`. A hook there replaces the call (`call [rip + slot]`, 6 bytes). On Linux
/// (System V, 3.4.4) the fifth argument is `r8` and the call is `call reg` (Linux 2.0.101321:
/// `call r10` at 0xac961d0, the method loaded from the vtable at 0xac96160).
pub fn list_call(ix: &Index<'_>) -> Found<usize> {
    let rows = rows(ix)?;
    let render = ix.func(rows.sidebar)?;
    let steps = render.flat_steps();
    let regs = regs_of(ix, &steps);
    let first = ix.isa.arg(0).ok_or("no first argument register")?;
    let pushes = steps
        .iter()
        .enumerate()
        .filter(|(_, step)| step.op == Op::Call(rows.push))
        .map(|(at, _)| at)
        .collect::<Vec<_>>();
    let &last = pushes.last().ok_or("the render pushes no row")?;
    let Val::Stack(items) = regs[last][usize::from(first)] else {
        return Err("the last push takes no frame address".to_owned());
    };
    let copies = xmm_copies(ix, &steps, &regs, last + 1, steps.len());
    let copied = |frame: isize| {
        copies
            .iter()
            .any(|&(into, from)| into == frame && from == items)
    };
    let sp = ix.isa.sp();
    // System V: the fifth argument's register (Win64 has four).
    let fifth = ix.isa.arg(4);
    let sites = indirect_calls(ix, &steps[last + 1..])
        .into_iter()
        .filter(|&site| {
            let Some(at) = steps.iter().position(|step| step.at == site) else {
                return false;
            };
            let from = steps[..at]
                .iter()
                .rposition(|step| matches!(step.op, Op::Call(_)) || indirect_calls(ix, std::slice::from_ref(step)).len() == 1)
                .map_or(0, |call| call + 1);
            // In the register, copied since the last call (a later call finds the register's
            // old value, which no longer holds anything).
            let in_register = fifth.is_some_and(|r| match regs[at][usize::from(r)] {
                Val::Stack(frame) => xmm_copies(ix, &steps, &regs, from, at)
                    .iter()
                    .any(|&(into, source)| into == frame && source == items),
                _ => false,
            });
            in_register || (from..at).any(|store| {
                matches!(
                    steps[store].op,
                    Op::Store { value: Value::Reg(value), base, offset: 0x20, size: 8 }
                        if base == sp
                            && matches!(regs[store][usize::from(value)], Val::Stack(frame) if copied(frame))
                )
            })
        })
        .collect::<Vec<_>>();
    crate::one("the settings sidebar list call", &sites).map_err(|e| {
        let at: Vec<String> = sites.iter().map(|s| format!("{s:#x}")).collect();
        format!("{e} ({})", at.join(", "))
    })
}

/// Why `settings_sidebar_list` is missed: the render makes the list's `dyn` call itself.
fn list_inlined(ix: &Index<'_>, render: &Func<'_>, after: usize) -> String {
    let steps = render.steps();
    let tail = &steps[steps.partition_point(|step| step.at <= after)..];
    let indirect = indirect_calls(ix, tail)
        .into_iter()
        .map(|at| format!("{at:#x}"))
        .collect::<Vec<_>>();
    format!(
        "no list function: the render {:#x} makes the list's dyn call itself (indirect calls \
         after the last push at {after:#x}: {})",
        render.start,
        indirect.join(", ")
    )
}

fn page_loop(ix: &Index<'_>) -> Found<PageLoop> {
    let rows = rows(ix)?;
    let render = ix.func(rows.sidebar)?;
    let mut callees = render
        .calls()
        .into_iter()
        .filter(|&callee| callee != rows.row && callee != rows.push)
        .collect::<Vec<_>>();
    callees.sort_unstable();
    callees.dedup();
    let builders = callees
        .into_iter()
        .filter_map(|callee| {
            let func = ix.func(callee).ok()?;
            (func.size() <= MAX_BUILDER).then_some(())?;
            row_builder(ix, &func, rows.click_offset).map(|(vtable, len)| (callee, vtable, len))
        })
        .collect::<Vec<_>>();
    let (row, vtable, closure_len) = crate::one("the page row builder", &builders)?;
    let steps = render.flat_steps();
    let regs = regs_of(ix, &steps);
    let sites = steps
        .iter()
        .enumerate()
        .filter(|(_, step)| step.op == Op::Call(row))
        .map(|(at, _)| at)
        .collect::<Vec<_>>();
    let site = crate::one("the page row builder call", &sites)?;
    let closure = closure_arg(ix, &steps, &regs, site)?;
    // An earlier use of this stack slot may have an entirely different type. Prefer
    // the stores in the final call-free stretch if they construct the context here.
    let from = steps[..site]
        .iter()
        .rposition(crate::index::flow::calls)
        .ok_or("no calls before the sidebar row")?;
    let inline = inline_context(&steps, &regs, from + 1, site, closure, closure_len)?;
    let (clone_context, context_at, size, counted) = if let Some((size, counted)) = inline {
        (None, from, size, counted)
    } else {
        let (callee, at) = clone_into(ix, &steps, &regs, site, closure)
            .ok_or("no context clone into the sidebar closure")?;
        let (size, counted) = context_clone(ix, callee)?;
        (Some(callee), at, size, counted)
    };
    let (weak, source) = weak_copy(ix, &steps, &regs, context_at, site, closure)
        .ok_or("no weak handle is copied into the closure")?;
    if usize::try_from(weak) != Ok(size) {
        return Err(format!(
            "the context writes {size:#x} bytes, the weak handle is at +{weak:#x}"
        ));
    }
    if clone_context.is_none()
        && !xmm_copies(ix, &steps, &regs, context_at + 1, site)
            .contains(&(closure + weak + 16, source + 16))
    {
        return Err("incomplete inline weak handle copy".into());
    }
    let clone_weak = clone_into(ix, &steps, &regs, context_at, source)
        .map(|(callee, _)| callee)
        .ok_or_else(|| format!("no call clones the weak handle into {source:#x}"))?;
    let page = page_store(&steps, &regs, context_at, site, closure)
        .ok_or("no page byte is stored into the closure")?;
    if page != weak + 0x20 || usize::try_from(page).map_or(true, |p| p >= closure_len) {
        return Err("weak handle and page do not fit the sidebar closure".into());
    }
    Ok(PageLoop {
        row,
        vtable,
        closure_len,
        clone_context,
        counted,
        clone_weak,
        weak: usize::try_from(weak).map_err(|_| "negative weak offset")?,
        page: usize::try_from(page).map_err(|_| "negative page offset")?,
    })
}

/// `(vtable, closure size)` of a page row builder: it copies a closure of a constant size and
/// stores a vtable's address at `click_offset` of the row it returns.
fn row_builder(ix: &Index<'_>, func: &Func<'_>, click_offset: usize) -> Option<(usize, usize)> {
    let out = ix.isa.slot()?;
    let steps = func.flat_steps();
    let mut addrs = [None::<usize>; 32];
    let mut stored = Vec::new();
    crate::index::flow::follow(ix.isa, &steps, out, |step, holds| {
        match step.op {
            Op::Addr { reg, target } => addrs[usize::from(reg)] = Some(target),
            Op::Store {
                value: Value::Reg(value),
                base,
                offset,
                size: 8,
            } if holds(base) && usize::try_from(offset).ok() == Some(click_offset) => {
                if let Some(target) = addrs[usize::from(value)] {
                    stored.push(target);
                }
            }
            _ => {}
        }
        for reg in 0..32_u8 {
            if step.writes & 1 << reg != 0
                && !matches!(step.op, Op::Addr { reg: r, .. } if r == reg)
            {
                addrs[usize::from(reg)] = None;
            }
        }
    });
    let [vtable] = stored[..] else {
        return None;
    };
    if ix.func(vtable).is_ok() || ix.image.is_function(vtable) {
        return None;
    }
    let regs = regs_of(ix, &steps);
    let mut lens = locate::copies(ix, &steps, &regs)
        .into_iter()
        .map(|copy| copy.len)
        .filter(|&len| (0x20..=MAX_CLOSURE).contains(&len))
        .collect::<Vec<_>>();
    lens.sort_unstable();
    lens.dedup();
    let [len] = lens[..] else {
        return None;
    };
    Some((vtable, len))
}

/// The frame slot the call at `site` gets the closure's address in, as a stack argument: the
/// last stack argument stored before it that holds a frame address.
fn closure_arg(
    ix: &Index<'_>,
    steps: &[Step],
    regs: &[crate::index::flow::Regs],
    site: usize,
) -> Found<isize> {
    let sp = ix.isa.sp();
    let from = steps[..site]
        .iter()
        .rposition(|step| matches!(step.op, Op::Call(_)))
        .map_or(0, |at| at + 1);
    let mut frames = Vec::new();
    for at in from..site {
        if let Op::Store {
            value: Value::Reg(value),
            base,
            size: 8,
            ..
        } = steps[at].op
            && base == sp
            && let Val::Stack(frame) = regs[at][usize::from(value)]
        {
            frames.push(frame);
        }
        // System V passes the stack arguments with `push reg` (task 3.4.2).
        if let Some(frame) = pushed_frame(ix, &steps[at], &regs[at]) {
            frames.push(frame);
        }
    }
    // The closure is the last pointer argument (the builder's eighth on Win64, its seventh, the
    // first on the stack, on System V).
    frames.last().copied().ok_or_else(|| {
        format!(
            "the row builder call at {:#x} takes no frame address",
            steps[site].at
        )
    })
}

/// The frame address a System V `push reg` puts on the stack, when `reg` holds one.
fn pushed_frame(ix: &Index<'_>, step: &Step, regs: &crate::index::flow::Regs) -> Option<isize> {
    use iced_x86::{Mnemonic, OpKind, Register};
    if matches!(ix.isa, crate::index::Isa::X86_64 { win64: true }) {
        return None;
    }
    let code = ix.image.read(step.at, usize::from(step.len))?;
    let insn = iced_x86::Decoder::with_ip(64, code, step.at as u64, 0).decode();
    if insn.mnemonic() != Mnemonic::Push || insn.op0_kind() != OpKind::Register {
        return None;
    }
    let reg = insn.op0_register();
    if !reg.is_gpr64() {
        return None;
    }
    let number = reg as usize - Register::RAX as usize;
    match regs.get(number)? {
        Val::Stack(frame) => Some(*frame),
        _ => None,
    }
}

/// The last call before step `before` whose first argument is the frame address `frame`, with
/// its step: what fills that slot.
fn clone_into(
    ix: &Index<'_>,
    steps: &[Step],
    regs: &[crate::index::flow::Regs],
    before: usize,
    frame: isize,
) -> Option<(usize, usize)> {
    let first: Reg = ix.isa.arg(0)?;
    let from = before.saturating_sub(LOOP_CALLS * 16);
    (from..before).rev().find_map(|at| match steps[at].op {
        Op::Call(callee) if regs[at][usize::from(first)] == Val::Stack(frame) => ix
            .func(callee)
            .is_ok_and(|func| func.size() <= MAX_CLONE)
            .then_some((callee, at)),
        _ => None,
    })
}

/// `(offset in the closure, source frame slot)` of the weak handle: the lowest 16-byte store into
/// the closure between the context's clone and the row builder call, of an `xmm` register loaded
/// from another frame slot.
fn weak_copy(
    ix: &Index<'_>,
    steps: &[Step],
    regs: &[crate::index::flow::Regs],
    from: usize,
    to: usize,
    closure: isize,
) -> Option<(isize, isize)> {
    xmm_copies(ix, steps, regs, from + 1, to)
        .into_iter()
        .map(|(into, source)| (into - closure, source))
        .filter(|&(into, _)| into > 0)
        .min()
}

/// `(to, from)` frame slots of each 16-byte copy through an `xmm` register among `steps[from..to]`.
fn xmm_copies(
    ix: &Index<'_>,
    steps: &[Step],
    regs: &[crate::index::flow::Regs],
    from: usize,
    to: usize,
) -> Vec<(isize, isize)> {
    use iced_x86::{OpKind, Register};
    let frame_of = |at: usize, insn: &iced_x86::Instruction| {
        let base = insn.memory_base().full_register();
        if !base.is_gpr64() || insn.memory_index() != Register::None {
            return None;
        }
        match regs[at][base.number()] {
            Val::Stack(frame) => Some(frame + insn.memory_displacement64().cast_signed() as isize),
            _ => None,
        }
    };
    let mut loaded = [None::<isize>; 32];
    let mut found = Vec::new();
    for (at, step) in steps.iter().enumerate().take(to).skip(from) {
        let Some(code) = ix.image.read(step.at, usize::from(step.len)) else {
            continue;
        };
        let insn = iced_x86::Decoder::with_ip(64, code, step.at as u64, 0).decode();
        if insn.op_count() != 2 || insn.memory_size().size() != 16 {
            continue;
        }
        match (insn.op0_kind(), insn.op1_kind()) {
            (OpKind::Register, OpKind::Memory) if insn.op0_register().is_xmm() => {
                loaded[insn.op0_register().number()] = frame_of(at, &insn);
            }
            (OpKind::Memory, OpKind::Register) if insn.op1_register().is_xmm() => {
                if let (Some(into), Some(source)) =
                    (frame_of(at, &insn), loaded[insn.op1_register().number()])
                {
                    found.push((into, source));
                }
            }
            _ => {}
        }
    }
    found
}

/// The offset of the page byte: a byte store into the closure between the context's clone and
/// the row builder call.
fn page_store(
    steps: &[Step],
    regs: &[crate::index::flow::Regs],
    from: usize,
    to: usize,
    closure: isize,
) -> Option<isize> {
    let mut found = (from + 1..to)
        .filter_map(|at| match steps[at].op {
            Op::Store {
                base,
                offset,
                size: 1,
                ..
            } => match regs[at][usize::from(base)] {
                Val::Stack(frame) if frame + offset > closure => Some(frame + offset - closure),
                _ => None,
            },
            _ => None,
        })
        .filter(|&into| into < MAX_CLOSURE as isize)
        .collect::<Vec<_>>();
    found.sort_unstable();
    found.dedup();
    match found[..] {
        [only] => Some(only),
        _ => None,
    }
}

/// A contiguous context written by the render itself. Track the register's *current*
/// load and increment. In particular a reused register is not another counted pointer.
/// A partial construction must not fall back to a stale call using the same stack slot.
fn inline_context(
    steps: &[Step],
    regs: &[crate::index::flow::Regs],
    from: usize,
    site: usize,
    closure: isize,
    len: usize,
) -> Found<Option<(usize, Vec<usize>)>> {
    use crate::index::Native;
    let mut loads = [None; 32];
    let mut increments = 0u32;
    let mut retained = Vec::new();
    let mut words = Vec::new();
    let mut counted = Vec::new();
    for at in from..site {
        let step = &steps[at];
        if let Op::Store {
            base,
            offset,
            value: Value::Reg(value),
            size: 8,
        } = step.op
            && let Val::Stack(frame) = regs[at][usize::from(base)]
            && let Ok(dest) = usize::try_from(frame + offset - closure)
            && dest < len
        {
            words.push(dest);
            if increments & (1 << value) != 0 {
                if loads[usize::from(value)] != Some(dest as isize) {
                    return Err("counted pointer moved to a different context field".into());
                }
                counted.push(dest);
            }
        }
        increments &= !step.writes;
        for (reg, load) in loads.iter_mut().enumerate() {
            if step.writes & (1 << reg) != 0 {
                *load = None;
            }
        }
        match step.op {
            Op::Load {
                reg,
                offset,
                size: 8,
                ..
            } => loads[usize::from(reg)] = Some(offset),
            Op::Atomic { base, offset: 0 }
                if matches!(step.native, Native::X86(iced_x86::Mnemonic::Inc)) =>
            {
                // The same enum field can be retained on both sides of a tag test.
                // Every such field must survive to a store, even if another one matches.
                let source = loads[usize::from(base)]
                    .and_then(|n| usize::try_from(n).ok())
                    .ok_or("inline increment without a context pointer load")?;
                retained.push(source);
                increments |= 1 << base;
            }
            _ => {}
        }
    }
    if words.is_empty() {
        return Ok(None);
    }
    words.sort_unstable();
    if counted.is_empty() || !words.iter().copied().eq((0..words.len()).map(|i| i * 8)) {
        return Err("incomplete inline sidebar context or no counted pointers".into());
    }
    counted.sort_unstable();
    retained.sort_unstable();
    retained.dedup();
    if retained != counted {
        return Err("not every increment reaches a sidebar context store".into());
    }
    Ok(Some((words.len() * 8, counted)))
}

/// `(size, counted pointers)` the context clone writes: the size is the end of its last 8-byte
/// store into its output, the counted pointers the stores of a register it increments with a
/// `lock inc`.
fn context_clone(ix: &Index<'_>, clone: usize) -> Found<(usize, Vec<usize>)> {
    let func = ix.func(clone)?;
    let out = ix.isa.arg(0).ok_or("no first argument register")?;
    let steps = func.steps();
    let mut counted_regs = 0_u32;
    let mut end = 0_isize;
    let mut counted = Vec::new();
    crate::index::flow::follow(ix.isa, &steps, out, |step, holds| {
        match step.op {
            Op::Atomic { base, offset: 0 }
                if matches!(
                    step.native,
                    crate::index::Native::X86(iced_x86::Mnemonic::Inc)
                ) =>
            {
                counted_regs |= 1 << base;
            }
            Op::Store {
                value: Value::Reg(value),
                base,
                offset,
                size: 8,
            } if holds(base) => {
                end = end.max(offset + 8);
                if counted_regs & 1 << value != 0 {
                    counted.push(offset);
                }
            }
            _ => {}
        }
        counted_regs &= !step.writes;
    });
    let size = usize::try_from(end).map_err(|_| "the context clone stores nothing".to_owned())?;
    let mut counted = counted
        .into_iter()
        .filter_map(|offset| usize::try_from(offset).ok())
        .collect::<Vec<_>>();
    counted.sort_unstable();
    counted.dedup();
    if counted.is_empty() {
        return Err(format!(
            "the context clone {clone:#x} increments no pointer it stores"
        ));
    }
    Ok((size, counted))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::image::{Format, Image, Pdata, Segment};
    use crate::index::Isa;

    const TEXT: usize = 0x1000;

    fn image(code: &[u8]) -> Image<'_> {
        let mut pdata = Vec::new();
        for word in [TEXT as u32, (TEXT + code.len()) as u32, 0] {
            pdata.extend(word.to_le_bytes());
        }
        Image {
            path: "sidebar.exe".into(),
            format: Format::Pe,
            build_id: None,
            segments: vec![
                Segment {
                    addr: TEXT,
                    bytes: code.into(),
                    executable: true,
                    writable: false,
                },
                Segment {
                    addr: 0x2000,
                    bytes: pdata.into(),
                    executable: false,
                    writable: false,
                },
            ],
            eh_frame_hdr: None,
            arm_exidx: None,
            pdata: Pdata::new(0x8664, 0, 0x2000, 12),
            pointer_width: 8,
            function_starts: None,
            data_hits: Default::default(),
        }
    }

    #[test]
    fn full_push_copies_an_item_and_stores_length() {
        let code = [
            0x41, 0xb8, 0xa8, 0, 0, 0, // mov r8d,0xa8
            0xe8, 7, 0, 0, 0, // call copy stub at the final ret
            0x48, 0xff, 0xc6, // inc rsi
            0x48, 0x89, 0x73, 0x10, // mov [rbx+16],rsi
            0xc3,
        ];
        let image = image(&code);
        let ix = Index::new(&image, Isa::X86_64 { win64: true });
        let helper = ix.func(TEXT).unwrap().steps();
        assert_eq!(classify_push(&ix, &helper, None), Ok(false));
        assert!(classify_push(&ix, &helper, Some(0xa8)).is_err());
        assert!(classify_push(&ix, &helper[..2], None).is_err());
    }

    #[test]
    fn grow_requires_matching_capacity_size_alignment_and_caller_copy() {
        let code = [
            0x48, 0x8b, 0x11, // mov rdx,[rcx]
            0x48, 0xc7, 0x44, 0x24, 0x20, 0xa8, 0, 0, 0, // [rsp+32] = 0xa8
            0x41, 0xb8, 1, 0, 0, 0, // additional
            0x41, 0xb9, 8, 0, 0, 0, // align
            0xe8, 0, 0, 0, 0, 0xc3, // call stub within the synthetic image
        ];
        for (at, byte, valid) in [(20, 8, true), (20, 4, false), (8, 0xb0, false), (14, 2, false)] {
            let mut code = code;
            code[at] = byte;
            let image = image(&code);
            let ix = Index::new(&image, Isa::X86_64 { win64: true });
            let helper = ix.func(TEXT).unwrap().steps();
            assert_eq!(
                classify_push(&ix, &helper, Some(0xa8)).ok(),
                valid.then_some(true)
            );
            assert!(classify_push(&ix, &helper, None).is_err());
            assert!(classify_push(&ix, &helper, Some(0xb0)).is_err());
        }
    }

    #[test]
    fn outlined_clone_requires_an_incremented_store() {
        for (op, genuine) in [(0x00, true), (0x08, false)] {
            let code = [
                0x48, 0x8b, 0x42, 8, // mov rax,[rdx+8]
                0xf0, 0x48, 0xff, op, // lock inc [rax] (or lock dec)
                0x48, 0x89, 0x41, 8, // mov [rcx+8],rax
                0xc3,
            ];
            let image = image(&code);
            let ix = Index::new(&image, Isa::X86_64 { win64: true });
            let result = context_clone(&ix, TEXT);
            if genuine {
                assert_eq!(result, Ok((16, vec![8])));
            } else {
                assert!(result.is_err());
            }
        }
    }

    #[test]
    fn inline_clone_ignores_earlier_slot_reuse_and_rejects_stale_registers() {
        let code = vec![
            0x48, 0x89, 0xe1, // mov rcx,rsp
            0xe8, 0xf8, 0xff, 0xff, 0xff, // unrelated call into the same slot
            0x48, 0x8b, 0x48, 8, // mov rcx,[rax+8]
            0xf0, 0x48, 0xff, 1, // lock inc [rcx]
            0x48, 0x89, 0x14, 0x24, // mov [rsp],rdx
        ];
        for clobbered in [false, true] {
            let mut render = code.clone();
            if clobbered {
                render.extend([0x31, 0xc9]); // xor ecx,ecx
            }
            render.extend([0x48, 0x89, 0x4c, 0x24, 8, 0xc3]); // mov [rsp+8],rcx
            let image = image(&render);
            let ix = Index::new(&image, Isa::X86_64 { win64: true });
            let steps = ix.func(TEXT).unwrap().steps();
            let regs = regs_of(&ix, &steps);
            let call = steps.iter().position(crate::index::flow::calls).unwrap();
            assert_eq!(
                clone_into(&ix, &steps, &regs, steps.len(), 0),
                Some((TEXT, call))
            );
            let result = inline_context(&steps, &regs, call + 1, steps.len(), 0, 0x38);
            if clobbered {
                assert!(result.is_err());
            } else {
                assert_eq!(result, Ok(Some((16, vec![8]))));
            }
        }
    }
}
