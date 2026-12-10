#[derive(Clone, Debug)]
pub struct Reading { pub percent: u8, pub charging: bool }
pub fn aula_request(sequence: u8) -> [u8;20] {
    let mut b=[0u8;20]; b[0]=0x13; b[1]=0x4a; b[2]=sequence; b[19]=sum(&b[..19]); b
}
fn sum(b:&[u8])->u8 { b.iter().fold(0u8, |a,x| a.wrapping_add(*x)) }
pub fn aula(b:&[u8])->Option<Reading> {
    if b.len()!=20 || b[0]!=0x13 || b[1]&0x7f!=0x4a || b[2]&0x80!=0 || b[3]!=0 || b[19]!=sum(&b[..19]) || b[4]&15<2 || b[5]>100 || !matches!(b[6],1|0x10) { return None; }
    Some(Reading{percent:b[5],charging:b[6]==0x10})
}
pub fn vxe_request(cmd:u8)->[u8;17] { let mut b=[0u8;17]; b[0]=8;b[1]=cmd;b[16]=0x55u8.wrapping_sub(sum(&b[..16]));b }
pub fn vxe_valid(b:&[u8],cmd:u8)->bool { b.len()>=17 && b[0]==8 && b[1]==cmd && b[16]==0x55u8.wrapping_sub(sum(&b[..16])) }
pub fn vxe(b:&[u8])->Option<Reading> { if !vxe_valid(b,4)||b[6]>100{return None;} Some(Reading{percent:b[6],charging:b[7]==1}) }
#[cfg(test)] mod tests { use super::*; #[test] fn aula_frame(){let mut b=aula_request(0);b[4]=2;b[5]=65;b[6]=0x10;b[19]=sum(&b[..19]);assert_eq!(aula(&b).unwrap().percent,65);b[5]=101;assert!(aula(&b).is_none());} #[test] fn vxe_frame(){let mut b=vxe_request(4);b[6]=60;b[16]=0x55u8.wrapping_sub(sum(&b[..16]));assert_eq!(vxe(&b).unwrap().percent,60);assert!(vxe(&b[..8]).is_none());} }
